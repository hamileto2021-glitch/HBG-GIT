using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace CSM.Infrastructure;

public static class DataProtectionSecurity
{
    public const string WebApplicationName = "CSM.Web";

    // Keep the historical Web discriminator and allow API Development hosts to
    // retain their framework-derived discriminator when no override is supplied.
    public static IDataProtectionBuilder Configure(
        this IDataProtectionBuilder builder,
        IConfiguration configuration,
        bool isDevelopment,
        bool isApi)
    {
        var name = configuration["DataProtection:ApplicationName"];
        if (isApi)
        {
            if ((!isDevelopment || name is not null) &&
                (string.IsNullOrWhiteSpace(name) || name != name.Trim() ||
                 string.Equals(name, WebApplicationName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(
                    "DataProtection:ApplicationName must be an explicit API discriminator distinct from CSM.Web.");
            if (name is not null)
                builder.SetApplicationName(name);
        }
        else
        {
            if (name is not null && name != WebApplicationName)
                throw new InvalidOperationException(
                    "DataProtection:ApplicationName for Web must remain CSM.Web.");
            builder.SetApplicationName(WebApplicationName);
        }

        builder.SetDefaultKeyLifetime(TimeSpan.FromDays(90));

        var current = configuration.GetSection("DataProtection:Certificate");
        var previous = configuration.GetSection("DataProtection:PreviousCertificates").GetChildren().ToArray();
        if (string.IsNullOrWhiteSpace(current["Path"]))
        {
            if (!isDevelopment || current.Exists() || previous.Length != 0)
                throw new InvalidOperationException(
                    "DataProtection:Certificate:Path is required when certificate protection is configured or outside Development.");
            return builder;
        }

        var certificates = new List<X509Certificate2>();
        try
        {
            certificates.Add(LoadCertificate(current, requireCurrentValidity: true));
            foreach (var section in previous)
                certificates.Add(LoadCertificate(section, requireCurrentValidity: false));

            // Register the current encryption certificate and every retained
            // decryption certificate. The options retain them for host lifetime.
            builder.ProtectKeysWithCertificate(certificates[0]);
            builder.UnprotectKeysWithAnyCertificate(certificates.ToArray());
            return builder;
        }
        catch
        {
            foreach (var certificate in certificates)
                certificate.Dispose();
            throw;
        }
    }

    private static X509Certificate2 LoadCertificate(IConfigurationSection section, bool requireCurrentValidity)
    {
        X509Certificate2? certificate = null;
        try
        {
            var path = section["Path"];
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new CryptographicException();
            certificate = X509CertificateLoader.LoadPkcs12FromFile(
                path, section["Password"], X509KeyStorageFlags.EphemeralKeySet);
            using var privateKey = certificate.GetRSAPrivateKey();
            if (privateKey is null || privateKey.KeySize < 2048)
                throw new CryptographicException();
            var now = DateTime.UtcNow;
            if (requireCurrentValidity &&
                (certificate.NotBefore.ToUniversalTime() > now || certificate.NotAfter.ToUniversalTime() <= now))
                throw new CryptographicException();
            var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
            if (usage is not null && (usage.KeyUsages & X509KeyUsageFlags.KeyEncipherment) == 0)
                throw new CryptographicException();
            return certificate;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException
                                   or ArgumentException or NotSupportedException)
        {
            certificate?.Dispose();
            // Do not include PFX file names, passwords or underlying exception messages.
            throw new InvalidOperationException(
                "Data Protection certificate configuration is invalid. Supply a readable absolute PFX path with an RSA private key of at least 2048 bits, key encipherment usage if specified, and a valid current certificate.");
        }
    }
}
