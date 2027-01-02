using CSM.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CSM.Infrastructure.Tests;

public sealed class ProductionConfigurationValidatorTests
{
    private static Dictionary<string, string?> Valid() => new()
    {
        ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=csm;Username=csm;SSL Mode=VerifyFull",
        ["AllowedHosts"] = "api.example.test;web.example.test",
        ["Jwt:Issuer"] = "CSM.Api",
        ["Jwt:Audience"] = "CSM.Client",
        ["Jwt:SecretKey"] = "Test-only-unique-key-0123456789-abcd",
        ["R2:ServiceUrl"] = "https://storage.example.test",
        ["R2:AccessKeyId"] = "test-access",
        ["R2:SecretAccessKey"] = "test-secret",
        ["R2:BucketName"] = "test-bucket",
        ["ApiSettings:BaseUrl"] = "https://api.example.test/api/"
    };

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void ApiAcceptsCompleteConfigurationWithoutOptionalIntegrations() =>
        ProductionConfigurationValidator.ValidateApi(Config(Valid()));

    [Fact]
    public void WebAcceptsConfigurationWithoutApiSecrets()
    {
        var values = Valid();
        foreach (var key in values.Keys.Where(k => k.StartsWith("Jwt:") || k.StartsWith("R2:")).ToArray())
            values.Remove(key);
        ProductionConfigurationValidator.ValidateWeb(Config(values));
    }

    [Theory]
    [InlineData("Database:Provider", "SqlServer", "PostgreSQL")]
    [InlineData("ConnectionStrings:DefaultConnection", "", "PostgreSQL")]
    [InlineData("AllowedHosts", "*", "AllowedHosts")]
    [InlineData("AllowedHosts", "api.example.test,web.example.test", "AllowedHosts")]
    [InlineData("AllowedHosts", "https://api.example.test", "AllowedHosts")]
    [InlineData("AllowedHosts", "api.example.test:443", "AllowedHosts")]
    [InlineData("Jwt:Issuer", "", "Jwt:Issuer")]
    [InlineData("Jwt:Audience", "", "Jwt:Audience")]
    [InlineData("Jwt:SecretKey", "short", "Jwt:SecretKey")]
    [InlineData("Jwt:SecretKey", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Jwt:SecretKey")]
    [InlineData("Jwt:SecretKey", "CSM-Local-Development-JWT-Key-2026-Long", "Jwt:SecretKey")]
    [InlineData("Jwt:AccessTokenMinutes", "61", "Jwt:AccessTokenMinutes")]
    [InlineData("Jwt:AccessTokenMinutes", "invalid", "Jwt:AccessTokenMinutes")]
    [InlineData("Jwt:RefreshTokenDays", "0", "Jwt:RefreshTokenDays")]
    [InlineData("R2:ServiceUrl", "http://storage.example.test", "R2:ServiceUrl")]
    [InlineData("R2:ServiceUrl", "https://storage.example.test/path", "R2:ServiceUrl")]
    [InlineData("R2:AccessKeyId", "", "R2:AccessKeyId")]
    [InlineData("R2:SecretAccessKey", "", "R2:SecretAccessKey")]
    [InlineData("R2:BucketName", "", "R2:BucketName")]
    [InlineData("Google:ClientId", "invalid-client", "Google:ClientId")]
    [InlineData("GmailSmtp:SenderEmail", "test@example.test", "GmailSmtp:AppPassword")]
    [InlineData("PasswordReset:PublicWebUrl", "http://web.example.test", "PasswordReset:PublicWebUrl")]
    public void ApiRejectsInvalidConfiguration(string key, string value, string expected)
    {
        var values = Valid();
        values[key] = value;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ProductionConfigurationValidator.ValidateApi(Config(values)));
        Assert.Contains(expected, ex.Message);
    }

    [Theory]
    [InlineData("http://api.example.test/api/")]
    [InlineData("https://api.example.test/api")]
    [InlineData("https://api.example.test/api/?q=1")]
    [InlineData("https://user:password@api.example.test/api/")]
    public void WebRejectsInvalidApiUrl(string url)
    {
        var values = Valid();
        values["ApiSettings:BaseUrl"] = url;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ProductionConfigurationValidator.ValidateWeb(Config(values)));
        Assert.Contains("ApiSettings:BaseUrl", ex.Message);
    }

    [Fact]
    public void ApiAcceptsCompleteOptionalIntegrations()
    {
        var values = Valid();
        values["Google:ClientId"] = "12345-test.apps.googleusercontent.com";
        values["GmailSmtp:SenderEmail"] = "test@example.test";
        values["GmailSmtp:AppPassword"] = "test-only-password";
        values["PasswordReset:PublicWebUrl"] = "https://web.example.test";
        ProductionConfigurationValidator.ValidateApi(Config(values));
    }

    [Fact]
    public void DatabaseUrlIsAcceptedWhenExplicitConnectionIsMissing()
    {
        var values = Valid();
        values.Remove("ConnectionStrings:DefaultConnection");
        values["DATABASE_URL"] = "postgresql://test:password@localhost/csm?sslmode=verify-full";
        ProductionConfigurationValidator.ValidateApi(Config(values));
    }

    [Fact]
    public void InvalidConfigurationDoesNotDiscloseSecretValues()
    {
        var values = Valid();
        const string secret = "do-not-disclose-this-value";
        values["ConnectionStrings:DefaultConnection"] = "UnknownKey=" + secret;
        values["Jwt:SecretKey"] = secret;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ProductionConfigurationValidator.ValidateApi(Config(values)));
        Assert.DoesNotContain(secret, ex.ToString());
        Assert.Null(ex.InnerException);
    }

    [Theory]
    [InlineData("Disable")]
    [InlineData("Allow")]
    [InlineData("Prefer")]
    [InlineData("Require")]
    [InlineData("VerifyCA")]
    public void BothHostsRejectUnverifiedTls(string mode)
    {
        var values = Valid();
        values["ConnectionStrings:DefaultConnection"] =
            "Host=localhost;Database=csm;Username=csm;SSL Mode=" + mode;
        var configuration = Config(values);
        Assert.Contains("VerifyFull", Assert.Throws<InvalidOperationException>(() =>
            ProductionConfigurationValidator.ValidateApi(configuration)).Message);
        Assert.Contains("VerifyFull", Assert.Throws<InvalidOperationException>(() =>
            ProductionConfigurationValidator.ValidateWeb(configuration)).Message);
    }

    [Fact]
    public void ProductionRejectsImplicitTlsMode()
    {
        var values = Valid();
        values["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=csm;Username=csm";
        Assert.Throws<InvalidOperationException>(() =>
            PostgreSqlConnectionConfiguration.Resolve(Config(values), requireVerifiedTls: true));
    }

    [Fact]
    public void DevelopmentCanUseLocalPostgreSqlWithoutTls()
    {
        var values = Valid();
        values["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=csm;Username=csm;SSL Mode=Disable";
        Assert.Equal(Npgsql.SslMode.Disable,
            PostgreSqlConnectionConfiguration.Resolve(Config(values)).SslMode);
    }

    [Fact]
    public void ProductionDisablesGssEncryptionAndPreservesCaPath()
    {
        var values = Valid();
        values["ConnectionStrings:DefaultConnection"] += ";Root Certificate=/certs/root.pem;GSS Encryption Mode=Prefer";
        var connection = PostgreSqlConnectionConfiguration.Resolve(Config(values), requireVerifiedTls: true);
        Assert.Equal(Npgsql.SslMode.VerifyFull, connection.SslMode);
        Assert.Equal(Npgsql.GssEncryptionMode.Disable, connection.GssEncryptionMode);
        Assert.Equal("/certs/root.pem", connection.RootCertificate);
    }

    [Theory]
    [InlineData("sslmode=verify-full&sslrootcert=%2Fcerts%2Froot.pem")]
    [InlineData("sslrootcert=%2Fcerts%2Froot.pem&sslmode=verify-full")]
    public void UrlPreservesCertificateRegardlessOfQueryOrder(string query)
    {
        var values = Valid();
        values.Remove("ConnectionStrings:DefaultConnection");
        values["DATABASE_URL"] = "postgresql://test:password@db.example.test/csm?" + query;
        var connection = PostgreSqlConnectionConfiguration.Resolve(Config(values), requireVerifiedTls: true);
        Assert.Equal(Npgsql.SslMode.VerifyFull, connection.SslMode);
        Assert.Equal("/certs/root.pem", connection.RootCertificate);
    }

    [Theory]
    [InlineData("sslmode=verify-full&sslmode=disable")]
    [InlineData("sslmode=verify-full&sslrootcert=a&sslrootcert=b")]
    [InlineData("sslmode=verify-full&channel_binding=require")]
    [InlineData("sslmode=verify-full&sslrootcert")]
    [InlineData("sslmode=require")]
    [InlineData("")]
    public void ProductionRejectsAmbiguousOrInsecureUrlOptions(string query)
    {
        var values = Valid();
        values.Remove("ConnectionStrings:DefaultConnection");
        values["DATABASE_URL"] = "postgresql://test:password@db.example.test/csm?" + query;
        Assert.Throws<InvalidOperationException>(() =>
            PostgreSqlConnectionConfiguration.Resolve(Config(values), requireVerifiedTls: true));
    }

    [Fact]
    public void ProductionRejectsUnixSocketTransport()
    {
        var values = Valid();
        values["ConnectionStrings:DefaultConnection"] = "Host=/var/run/postgresql;Database=csm;SSL Mode=VerifyFull";
        Assert.Throws<InvalidOperationException>(() =>
            PostgreSqlConnectionConfiguration.Resolve(Config(values), requireVerifiedTls: true));
    }

    [Fact]
    public void ProductionUsesConfiguredCaEnvironmentPath()
    {
        var values = Valid();
        values["PGSSLROOTCERT"] = "/certs/root.pem";
        var connection = PostgreSqlConnectionConfiguration.Resolve(Config(values), requireVerifiedTls: true);
        Assert.Equal("/certs/root.pem", connection.RootCertificate);
    }
}
