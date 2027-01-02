using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CSM.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace CSM.Infrastructure.Tests;

public sealed class DataProtectionSecurityTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "csm-dp-" + Guid.NewGuid().ToString("N"));
    private const string Password = "test-only-pfx-password";

    private static IConfiguration Config(params (string Key, string? Value)[] entries) =>
        new ConfigurationBuilder().AddInMemoryCollection(entries.ToDictionary(x => x.Key, x => x.Value)).Build();

    private IDataProtectionBuilder Builder() => new ServiceCollection().AddDataProtection();

    [Fact]
    public void DevelopmentApiPreservesExistingDiscriminator()
    {
        var builder = Builder().SetApplicationName("legacy-api/");
        builder.Configure(Config(), true, true);
        using var services = builder.Services.BuildServiceProvider();
        Assert.Equal("legacy-api/", services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator);
    }

    [Fact]
    public void WebRetainsHistoricalName()
    {
        var builder = Builder().Configure(Config(), true, false);
        using var services = builder.Services.BuildServiceProvider();
        Assert.Equal("CSM.Web", services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("CSM.Web")]
    [InlineData("csm.web")]
    [InlineData(" api ")]
    public void ProductionApiRejectsInvalidName(string? name) =>
        Assert.Throws<InvalidOperationException>(() => Builder().Configure(Config(("DataProtection:ApplicationName", name)), false, true));

    [Fact]
    public void WebRejectsDiscriminatorChange() =>
        Assert.Throws<InvalidOperationException>(() => Builder().Configure(Config(("DataProtection:ApplicationName", "other")), true, false));

    [Fact]
    public void ProductionRequiresCertificate() =>
        Assert.Throws<InvalidOperationException>(() => Builder().Configure(Config(), false, false));

    [Fact]
    public void DevelopmentRejectsPartialCertificateConfiguration() =>
        Assert.Throws<InvalidOperationException>(() => Builder().Configure(Config(("DataProtection:Certificate:Password", "secret")), true, false));

    [Fact]
    public void MissingCertificateErrorDoesNotExposeSecrets()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Builder().Configure(Config(
            ("DataProtection:Certificate:Path", Path.Combine(directory, "secret-file.pfx")),
            ("DataProtection:Certificate:Password", "secret-password")), false, false));
        Assert.DoesNotContain("secret-file", error.ToString());
        Assert.DoesNotContain("secret-password", error.ToString());
    }

    [Fact]
    public void ExpiredCurrentCertificateIsRejected()
    {
        var path = CreateCertificate("expired", expired: true);
        Assert.Throws<InvalidOperationException>(() => Builder().Configure(Config(
            ("DataProtection:Certificate:Path", path), ("DataProtection:Certificate:Password", Password)), false, false));
    }

    [Fact]
    public void PlaintextLegacyKeyRemainsReadableAndNewKeyIsEncrypted()
    {
        var ring = Path.Combine(directory, "ring");
        Directory.CreateDirectory(ring);
        string oldPayload;
        using (var legacy = Provider(ring, Config(), true, true, "legacy-api/"))
            oldPayload = Protector(legacy).Protect("legacy MFA state");

        var cert = CreateCertificate("current");
        var config = Config(("DataProtection:ApplicationName", "legacy-api/"),
            ("DataProtection:Certificate:Path", cert), ("DataProtection:Certificate:Password", Password));
        using var secured = Provider(ring, config, false, true);
        Assert.Equal("legacy MFA state", Protector(secured).Unprotect(oldPayload));
        var now = DateTimeOffset.UtcNow;
        var key = secured.GetRequiredService<IKeyManager>().CreateNewKey(now, now.AddDays(90));
        var xml = File.ReadAllText(Path.Combine(ring, "key-" + key.KeyId + ".xml"));
        Assert.Contains("encryptedSecret", xml);
        Assert.Equal(TimeSpan.FromDays(90), secured.GetRequiredService<IOptions<KeyManagementOptions>>().Value.NewKeyLifetime);
    }

    [Fact]
    public void RotationPreservesOldPayloadAndApplicationIsolation()
    {
        var ring = Path.Combine(directory, "rotation");
        Directory.CreateDirectory(ring);
        var first = CreateCertificate("first");
        var second = CreateCertificate("second");
        string payload;
        using (var original = Provider(ring, Config(("DataProtection:ApplicationName", "CSM.Api"),
            ("DataProtection:Certificate:Path", first), ("DataProtection:Certificate:Password", Password)), false, true))
            payload = Protector(original).Protect("original");

        var rotated = Config(("DataProtection:ApplicationName", "CSM.Api"),
            ("DataProtection:Certificate:Path", second), ("DataProtection:Certificate:Password", Password),
            ("DataProtection:PreviousCertificates:0:Path", first), ("DataProtection:PreviousCertificates:0:Password", Password));
        using var api = Provider(ring, rotated, false, true);
        Assert.Equal("original", Protector(api).Unprotect(payload));
        var now = DateTimeOffset.UtcNow;
        var key = api.GetRequiredService<IKeyManager>().CreateNewKey(now, now.AddDays(90));
        Assert.Contains("encryptedSecret", File.ReadAllText(Path.Combine(ring, "key-" + key.KeyId + ".xml")));
        using var web = Provider(ring, Config(("DataProtection:Certificate:Path", second),
            ("DataProtection:Certificate:Password", Password), ("DataProtection:PreviousCertificates:0:Path", first),
            ("DataProtection:PreviousCertificates:0:Password", Password)), false, false);
        Assert.ThrowsAny<CryptographicException>(() => Protector(web).Unprotect(payload));
    }

    private static IDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("CSM.MFA.v1", "test-user");

    private static ServiceProvider Provider(string ring, IConfiguration configuration, bool development, bool api, string? legacyName = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var builder = services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(ring));
        if (legacyName is not null)
            builder.SetApplicationName(legacyName);
        builder.Configure(configuration, development, api);
        return services.BuildServiceProvider();
    }

    private string CreateCertificate(string name, bool expired = false)
    {
        Directory.CreateDirectory(directory);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10),
            DateTimeOffset.UtcNow.AddDays(expired ? -1 : 30));
        var path = Path.Combine(directory, name + ".pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, Password));
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }
}
