using Microsoft.Extensions.Configuration;
using Npgsql;

namespace CSM.Infrastructure.Persistence;

public static class PostgreSqlConnectionConfiguration
{
    public static NpgsqlConnectionStringBuilder Resolve(
        IConfiguration configuration,
        bool requireVerifiedTls = false)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var provider =
            configuration["Database:Provider"] ?? "PostgreSQL";

        if (!string.Equals(
                provider.Trim(),
                "PostgreSQL",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "PostgreSQL is the only supported database provider.");
        }

        var connectionString =
            configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = configuration["DATABASE_URL"];
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Configure ConnectionStrings:DefaultConnection or DATABASE_URL.");
        }

        NpgsqlConnectionStringBuilder builder;

        if (Uri.TryCreate(
                connectionString,
                UriKind.Absolute,
                out var databaseUri) &&
            (databaseUri.Scheme == "postgres" ||
             databaseUri.Scheme == "postgresql"))
        {
            var credentials = databaseUri.UserInfo.Split(
                ':',
                2,
                StringSplitOptions.None);

            if (credentials.Length != 2 ||
                string.IsNullOrWhiteSpace(credentials[0]) ||
                string.IsNullOrWhiteSpace(credentials[1]) ||
                string.IsNullOrWhiteSpace(
                    databaseUri.AbsolutePath.Trim('/')))
            {
                throw new InvalidOperationException(
                    "DATABASE_URL must include a database name, username, and password.");
            }

            var sslMode = Npgsql.SslMode.Require;
            string? rootCertificate = null;
            var sslModeSeen = false;
            var rootCertificateSeen = false;

            foreach (var parameter in databaseUri.Query
                .TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = parameter.Split('=', 2);

                var name = Uri.UnescapeDataString(parts[0]);
                if (parts.Length != 2)
                {
                    if (requireVerifiedTls)
                        throw new InvalidOperationException("DATABASE_URL contains a malformed query parameter.");
                    continue;
                }

                var value = Uri.UnescapeDataString(parts[1].Replace('+', ' '));
                if (string.Equals(name, "sslrootcert", StringComparison.OrdinalIgnoreCase))
                {
                    if (rootCertificateSeen || string.IsNullOrWhiteSpace(value))
                        throw new InvalidOperationException("DATABASE_URL contains an invalid or duplicate sslrootcert.");
                    rootCertificateSeen = true;
                    rootCertificate = value;
                    continue;
                }

                if (!string.Equals(name, "sslmode", StringComparison.OrdinalIgnoreCase))
                {
                    if (requireVerifiedTls)
                        throw new InvalidOperationException("DATABASE_URL contains an unsupported query parameter; use a PostgreSQL connection string for additional options.");
                    continue;
                }

                if (sslModeSeen)
                    throw new InvalidOperationException("DATABASE_URL contains duplicate sslmode parameters.");
                sslModeSeen = true;
                var requestedSslMode = value;

                sslMode = requestedSslMode.ToLowerInvariant() switch
                {
                    "disable" => Npgsql.SslMode.Disable,
                    "allow" => Npgsql.SslMode.Allow,
                    "prefer" => Npgsql.SslMode.Prefer,
                    "require" => Npgsql.SslMode.Require,
                    "verify-ca" => Npgsql.SslMode.VerifyCA,
                    "verify-full" => Npgsql.SslMode.VerifyFull,
                    _ => throw new InvalidOperationException(
                        "DATABASE_URL contains an unsupported sslmode value.")
                };

            }

            builder = new NpgsqlConnectionStringBuilder
            {
                Host = databaseUri.Host,
                Port = databaseUri.IsDefaultPort || databaseUri.Port < 1
                    ? 5432
                    : databaseUri.Port,
                Database = Uri.UnescapeDataString(
                    databaseUri.AbsolutePath.Trim('/')),
                Username = Uri.UnescapeDataString(credentials[0]),
                Password = Uri.UnescapeDataString(credentials[1]),
                SslMode = sslMode,
                RootCertificate = rootCertificate
            };
        }
        else
        {
            builder = new NpgsqlConnectionStringBuilder(
                connectionString);
        }

        if (string.IsNullOrWhiteSpace(builder.Host) ||
            string.IsNullOrWhiteSpace(builder.Database))
        {
            throw new InvalidOperationException(
                "The PostgreSQL connection configuration must include a host and database.");
        }

        if (requireVerifiedTls)
        {
            // VerifyFull authenticates both the CA and the server hostname.
            // Do not permit GSS session encryption or Unix sockets to replace TLS.
            if (builder.SslMode != SslMode.VerifyFull)
                throw new InvalidOperationException("PostgreSQL SSL Mode must be VerifyFull outside Development.");

            if (builder.Host!.Split(',', StringSplitOptions.TrimEntries).Any(host =>
                    string.IsNullOrWhiteSpace(host) || host.StartsWith('/') || host.StartsWith('@') || host.Contains('\\')))
                throw new InvalidOperationException("PostgreSQL TLS requires TCP hostnames or IP addresses.");

            builder.GssEncryptionMode = GssEncryptionMode.Disable;
        }

        // Resolve the CA path consistently for Npgsql and the backup utilities.
        if (string.IsNullOrWhiteSpace(builder.RootCertificate))
            builder.RootCertificate = configuration["PGSSLROOTCERT"];

        if (requireVerifiedTls && string.Equals(builder.RootCertificate, "system", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use an explicit PostgreSQL CA file or omit PGSSLROOTCERT to use the operating system trust store.");

        return builder;
    }
}
