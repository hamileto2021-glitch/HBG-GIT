using System.Net.Mail;
using Microsoft.Extensions.Configuration;

namespace CSM.Infrastructure.Persistence;

/// <summary>
/// Validates configuration before non-development hosts register services.
/// Does not attempt network connections or include configuration values in errors.
/// </summary>
public static class ProductionConfigurationValidator
{
    public static void ValidateApi(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();
        ValidateCommon(configuration, errors);

        Require(configuration, "Jwt:Issuer", errors);
        Require(configuration, "Jwt:Audience", errors);

        var key = configuration["Jwt:SecretKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32 ||
            key.Distinct().Count() < 8 ||
            string.Equals(key, "CSM-Local-Development-JWT-Key-2026-Long",
                StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Jwt:SecretKey must be a unique strong secret of at least 32 characters.");
        }

        ValidateInteger(configuration, "Jwt:AccessTokenMinutes", 15, 1, 60, errors);
        ValidateInteger(configuration, "Jwt:RefreshTokenDays", 30, 1, 90, errors);

        if (!IsHttpsUrl(configuration["R2:ServiceUrl"], originOnly: true))
            errors.Add("R2:ServiceUrl must be an absolute HTTPS origin.");
        Require(configuration, "R2:AccessKeyId", errors);
        Require(configuration, "R2:SecretAccessKey", errors);
        Require(configuration, "R2:BucketName", errors);

        var googleClient = configuration["Google:ClientId"];
        if (!string.IsNullOrWhiteSpace(googleClient))
        {
            const string suffix = ".apps.googleusercontent.com";
            if (!googleClient.EndsWith(suffix, StringComparison.Ordinal) ||
                googleClient.Length <= suffix.Length ||
                !googleClient[..^suffix.Length].All(c =>
                    char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                errors.Add("Google:ClientId must be a Google OAuth client ID when configured.");
            }
        }

        var sender = configuration["GmailSmtp:SenderEmail"];
        var password = configuration["GmailSmtp:AppPassword"];
        var resetUrl = configuration["PasswordReset:PublicWebUrl"];

        // The current integration has no Enabled flag: any supplied setting
        // means that email recovery configuration must be complete.
        if (new[] { sender, password, resetUrl }.Any(v => !string.IsNullOrWhiteSpace(v)))
        {
            if (string.IsNullOrWhiteSpace(sender) ||
                !MailAddress.TryCreate(sender, out var address) ||
                !string.Equals(address.Address, sender, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("GmailSmtp:SenderEmail must be a valid email address.");
            }

            Require(configuration, "GmailSmtp:AppPassword", errors);

            if (!IsHttpsUrl(resetUrl))
                errors.Add("PasswordReset:PublicWebUrl must be an absolute HTTPS URL.");
        }

        ThrowIfInvalid(errors);
    }

    public static void ValidateWeb(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();
        ValidateCommon(configuration, errors);

        var apiUrl = configuration["ApiSettings:BaseUrl"];
        if (!IsHttpsUrl(apiUrl) ||
            !Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri) ||
            !uri.AbsolutePath.EndsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("ApiSettings:BaseUrl must be an absolute HTTPS URL ending in /api/.");
        }

        ThrowIfInvalid(errors);
    }

    private static void ValidateCommon(IConfiguration configuration, List<string> errors)
    {
        try
        {
            _ = PostgreSqlConnectionConfiguration.Resolve(configuration, requireVerifiedTls: true);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            // Never expose a malformed connection string or inner exception.
            errors.Add("PostgreSQL configuration is invalid; check Database:Provider, the connection settings, and SSL Mode=VerifyFull.");
        }

        var hosts = configuration["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(hosts) ||
            hosts.Split(';', StringSplitOptions.TrimEntries).Any(host =>
                string.IsNullOrWhiteSpace(host) ||
                host.Contains('*') || host.Contains(',') ||
                host.Any(char.IsWhiteSpace) ||
                Uri.CheckHostName(host) == UriHostNameType.Unknown ||
                (host.Contains(':') && !(host.StartsWith('[') && host.EndsWith(']')))))
        {
            errors.Add("AllowedHosts must contain explicit hostnames separated by semicolons, without ports or wildcards.");
        }
    }

    private static bool IsHttpsUrl(string? value, bool originOnly = false)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            !value.Any(char.IsWhiteSpace) && !value.Contains('\\') &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host) &&
            string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment) && (!originOnly || uri.AbsolutePath == "/");
    }

    private static void Require(IConfiguration configuration, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(configuration[name]))
            errors.Add($"{name} is required.");
    }

    private static void ValidateInteger(IConfiguration configuration, string name,
        int defaultValue, int min, int max, List<string> errors)
    {
        var raw = configuration[name];
        var value = defaultValue;
        if ((raw is not null && !int.TryParse(raw, out value)) || value < min || value > max)
            errors.Add($"{name} must be between {min} and {max}.");
    }

    private static void ThrowIfInvalid(List<string> errors)
    {
        if (errors.Count != 0)
            throw new InvalidOperationException("Invalid production configuration: " + string.Join(" ", errors));
    }
}
