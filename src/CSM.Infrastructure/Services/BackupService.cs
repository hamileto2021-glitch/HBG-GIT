using System.Diagnostics;
using System.Text;
using CSM.Application.Common.Backup;
using CSM.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CSM.Infrastructure.Services;

public sealed class BackupService : IBackupService
{
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;

    public BackupService(IConfiguration configuration, IHostEnvironment environment)
    {
        _configuration = configuration;
        _environment = environment;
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
        var requireVerifiedTls = !_environment.IsDevelopment();
        var builder = PostgreSqlConnectionConfiguration.Resolve(
            _configuration, requireVerifiedTls);

        return new PostgresConnectionSettings(
            builder.Host ?? throw new InvalidOperationException(
                "The PostgreSQL host is required."),
            builder.Port,
            builder.Database ?? throw new InvalidOperationException(
                "The PostgreSQL database is required."),
            builder.Username ?? string.Empty,
            builder.Password ?? string.Empty,
            GetPostgresSslMode(builder.SslMode),
            builder.RootCertificate,
            requireVerifiedTls);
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

        if (!string.IsNullOrWhiteSpace(connection.RootCertificate))
            startInfo.Environment["PGSSLROOTCERT"] = connection.RootCertificate;
        else if (connection.RequireVerifiedTls)
            // PostgreSQL client 18 supports the system CA trust store.
            startInfo.Environment["PGSSLROOTCERT"] = "system";

        if (connection.RequireVerifiedTls)
            startInfo.Environment["PGGSSENCMODE"] = "disable";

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
        string SslMode,
        string? RootCertificate,
        bool RequireVerifiedTls);
}
