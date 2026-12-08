using System.Security.Claims;
using CSM.Application.Sites;
using CSM.Domain.Constants;
using CSM.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = AppRoles.SuperAdmin)]
public sealed class DiagnosticsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ISiteService _siteService;

    public DiagnosticsController(
        ApplicationDbContext db,
        ISiteService siteService)
    {
        _db = db;
        _siteService = siteService;
    }

    [HttpGet("production-check")]
    public async Task<IActionResult> ProductionCheck(
        CancellationToken cancellationToken)
    {
        var databaseName = _db.Database.GetDbConnection().Database;
        bool databaseConnected = false;
        string? databaseError = null;

        try
        {
            databaseConnected =
                await _db.Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            databaseError = $"{ex.GetType().Name}: {ex.Message}";
        }

        const string migrationId =
            "20261208002730_AddDataProtectionKeys";

        bool? migrationApplied = null;
        string? migrationError = null;

        try
        {
            var migrations =
                await _db.Database.GetAppliedMigrationsAsync(
                    cancellationToken);

            migrationApplied = migrations.Contains(migrationId);
        }
        catch (Exception ex)
        {
            migrationError = $"{ex.GetType().Name}: {ex.Message}";
        }

        bool? dataProtectionTableQueryable = null;
        string? dataProtectionTableError = null;

        try
        {
            await _db.DataProtectionKeys
                .AsNoTracking()
                .AnyAsync(cancellationToken);

            dataProtectionTableQueryable = true;
        }
        catch (Exception ex)
        {
            dataProtectionTableError =
                $"{ex.GetType().Name}: {ex.Message}";
        }

        var userIdValue =
            User.FindFirstValue(ClaimTypes.NameIdentifier);

        bool validUserId = Guid.TryParse(userIdValue, out var userId);
        bool? userExists = null;
        bool? userActive = null;

        if (validUserId)
        {
            try
            {
                var account = await _db.Users
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(x => x.Id == userId && !x.IsDeleted)
                    .Select(x => new { x.IsActive })
                    .SingleOrDefaultAsync(cancellationToken);

                userExists = account is not null;
                userActive = account?.IsActive;
            }
            catch (Exception ex)
            {
                databaseError =
                    $"{databaseError} User check: {ex.GetType().Name}: {ex.Message}";
            }
        }

        int? siteCount = null;
        int? totalSiteCount = null;
        int? nonDeletedSiteCount = null;
        int? deletedSiteCount = null;
        int? activeSiteCount = null;
        string? siteError = null;

        if (validUserId)
        {
            try
            {
                var allSites = _db.ConstructionSites
                    .IgnoreQueryFilters()
                    .AsNoTracking();

                totalSiteCount = await allSites.CountAsync(cancellationToken);
                nonDeletedSiteCount = await allSites.CountAsync(
                    x => !x.IsDeleted, cancellationToken);
                deletedSiteCount = await allSites.CountAsync(
                    x => x.IsDeleted, cancellationToken);
                activeSiteCount = await allSites.CountAsync(
                    x => !x.IsDeleted && x.IsActive, cancellationToken);

                var sites = await _siteService.GetAllAsync(
                    userId,
                    cancellationToken);

                siteCount = sites.Count;
            }
            catch (Exception ex)
            {
                siteError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        return Ok(new
        {
            Database = new
            {
                Connected = databaseConnected,
                Name = databaseName,
                Error = databaseError
            },
            DataProtection = new
            {
                MigrationId = migrationId,
                MigrationApplied = migrationApplied,
                MigrationError = migrationError,
                TableQueryable = dataProtectionTableQueryable,
                TableError = dataProtectionTableError
            },
            AuthenticatedUser = new
            {
                IdentifierClaimPresent =
                    !string.IsNullOrWhiteSpace(userIdValue),
                ValidIdentifier = validUserId,
                Exists = userExists,
                Active = userActive
            },
            Sites = new
            {
                Count = siteCount,
                TotalIncludingDeleted = totalSiteCount,
                NonDeleted = nonDeletedSiteCount,
                SoftDeleted = deletedSiteCount,
                Active = activeSiteCount,
                Error = siteError
            }
        });
    }
}
