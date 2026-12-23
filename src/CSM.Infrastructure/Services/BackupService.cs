using System.Diagnostics;
using System.Text;
using CSM.Application.Common.Backup;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace CSM.Infrastructure.Services;

public sealed class BackupService : IBackupService
{
    private readonly IConfiguration _configuration;

    public BackupService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public async Task<string> CreateBackupAsync(
        CancellationToken cancellationToken)
    {
        var connection = GetConnectionSettings();

        var fileName =
            $"CSM_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.dump";

        var backupPath = Path.Combine(
            Path.GetTempPath(),
            fileName);

        var arguments = new List<string>
        {
            "--no-password",
            "--no-owner",
            "--no-acl",
            "--format=custom",
            $"--file={backupPath}",
            $"--host={connection.Host}",
            $"--port={connection.Port}",
            $"--dbname={connection.Database}"
        };

        if (!string.IsNullOrWhiteSpace(connection.Username))
        {
            arguments.Add($"--username={connection.Username}");
        }

        try
        {
            await RunPostgresToolAsync(
                "pg_dump",
                arguments,
                connection,
                cancellationToken);

            if (!File.Exists(backupPath) ||
                new FileInfo(backupPath).Length == 0)
            {
                throw new InvalidOperationException(
                    "PostgreSQL did not produce a valid backup archive.");
            }

            return backupPath;
        }
        catch
        {
            try
            {
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
            }
            catch (IOException)
            {
                // Cleanup must not mask the original backup failure.
            }
            catch (UnauthorizedAccessException)
            {
                // Cleanup must not mask the original backup failure.
            }

            throw;
        }
    }

    public async Task RestoreBackupAsync(
        string backupFilePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath) ||
            !File.Exists(backupFilePath) ||
            !string.Equals(
                Path.GetExtension(backupFilePath),
                ".dump",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The PostgreSQL backup file path is invalid.");
        }

        await using (var stream = File.OpenRead(backupFilePath))
        {
            var header = new byte[5];

            if (stream.Length < header.Length)
            {
                throw new InvalidOperationException(
                    "The backup archive is invalid or incomplete.");
            }

            await stream.ReadExactlyAsync(
                header.AsMemory(),
                cancellationToken);

            if (Encoding.ASCII.GetString(header) != "PGDMP")
            {
                throw new InvalidOperationException(
                    "The selected file is not a PostgreSQL custom-format backup.");
            }
        }

        var connection = GetConnectionSettings();

        var arguments = new List<string>
        {
            "--no-password",
            "--clean",
            "--if-exists",
            "--no-owner",
            "--no-acl",
            "--exit-on-error",
            $"--host={connection.Host}",
            $"--port={connection.Port}",
            $"--dbname={connection.Database}"
        };

        if (!string.IsNullOrWhiteSpace(connection.Username))
        {
            arguments.Add($"--username={connection.Username}");
        }

        arguments.Add(backupFilePath);

        await RunPostgresToolAsync(
            "pg_restore",
            arguments,
            connection,
            cancellationToken);
    }

    private PostgresConnectionSettings GetConnectionSettings()
    {
        var connectionString =
            _configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = _configuration["DATABASE_URL"];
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

            foreach (var parameter in databaseUri.Query
                .TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = parameter.Split('=', 2);

                if (parts.Length != 2 ||
                    !string.Equals(
                        Uri.UnescapeDataString(parts[0]),
                        "sslmode",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var requestedSslMode = Uri.UnescapeDataString(
                    parts[1].Replace('+', ' '));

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

                break;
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
                SslMode = sslMode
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

        return new PostgresConnectionSettings(
            builder.Host,
            builder.Port,
            builder.Database,
            builder.Username ?? string.Empty,
            builder.Password ?? string.Empty,
            GetPostgresSslMode(builder.SslMode));
    }

    private static string GetPostgresSslMode(Npgsql.SslMode sslMode)
    {
        return sslMode switch
        {
            Npgsql.SslMode.Disable => "disable",
            Npgsql.SslMode.Allow => "allow",
            Npgsql.SslMode.Prefer => "prefer",
            Npgsql.SslMode.Require => "require",
            Npgsql.SslMode.VerifyCA => "verify-ca",
            Npgsql.SslMode.VerifyFull => "verify-full",
            _ => throw new InvalidOperationException(
                "Unsupported PostgreSQL SSL mode.")
        };
    }

    private static async Task RunPostgresToolAsync(
        string executable,
        IReadOnlyCollection<string> arguments,
        PostgresConnectionSettings connection,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(connection.Password))
        {
            startInfo.Environment["PGPASSWORD"] =
                connection.Password;
        }

        startInfo.Environment["PGSSLMODE"] =
            connection.SslMode;

        using var process = new Process
        {
            StartInfo = startInfo
        };

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException(
                    $"Could not start {executable}.");
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"{executable} is not installed or is not available on the API PATH.",
                ex);
        }

        var errorTask = process.StandardError.ReadToEndAsync();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(
                CancellationToken.None);

            throw;
        }

        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{executable} failed with exit code {process.ExitCode}: {error}");
        }
    }

    private sealed record PostgresConnectionSettings(
        string Host,
        int Port,
        string Database,
        string Username,
        string Password,
        string SslMode);
}
