using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CSM.Infrastructure.Persistence;

/// <summary>Separates normal application startup from explicit database writes.</summary>
public sealed record DatabaseStartupPolicy(
    bool MaintenanceMode, bool ApplyMigrations, bool Initialize, bool VerifySchema)
{
    public static DatabaseStartupPolicy Resolve(
        IConfiguration configuration, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var maintenance = ReadFlag(configuration, "Database:MaintenanceMode", false);
        var migrate = ReadFlag(configuration, "Database:ApplyMigrationsOnStartup", false);
        var initialize = ReadFlag(configuration, "Database:InitializeOnStartup",
            isDevelopment && !maintenance);

        if (!isDevelopment && !maintenance && (migrate || initialize))
            throw new InvalidOperationException(
                "Database writes outside Development require Database:MaintenanceMode=true.");

        if (maintenance && !migrate && !initialize)
            throw new InvalidOperationException(
                "Database maintenance requires migration or initialization to be enabled.");

        if (!isDevelopment && !initialize &&
            !string.IsNullOrWhiteSpace(configuration["CSM_BOOTSTRAP_ADMIN_PASSWORD"]))
            throw new InvalidOperationException(
                "CSM_BOOTSTRAP_ADMIN_PASSWORD is permitted only during initialization.");

        return new DatabaseStartupPolicy(maintenance, migrate, initialize,
            !isDevelopment || maintenance);
    }

    // Returns false for a successful one-shot maintenance job. Exceptions are
    // intentionally propagated: a failed job must never start serving requests.
    public async Task<bool> ExecuteAsync(
        Func<CancellationToken, Task> migrate,
        Func<CancellationToken, Task> verify,
        Func<CancellationToken, Task> initialize,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ApplyMigrations)
            await migrate(cancellationToken);
        if (VerifySchema)
            await verify(cancellationToken);
        if (Initialize)
            await initialize(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return !MaintenanceMode;
    }

    public static async Task VerifySchemaAsync(
        ApplicationDbContext dbContext, CancellationToken cancellationToken = default)
    {
        // Reject missing migration assemblies as well as pending or unexpected
        // migration IDs. This checks history, not the physical schema itself.
        var known = dbContext.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        if (known.Count == 0)
            throw new InvalidOperationException("No PostgreSQL migrations were discovered.");

        var applied = (await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        if (!known.SetEquals(applied))
            throw new InvalidOperationException(
                "PostgreSQL migration history does not match this release. Run authorized maintenance or verify the target database.");
    }

    private static bool ReadFlag(IConfiguration configuration, string key, bool fallback)
    {
        var value = configuration[key];
        if (value is null)
            return fallback;
        if (bool.TryParse(value, out var result))
            return result;
        throw new InvalidOperationException($"{key} must be true or false.");
    }
}
