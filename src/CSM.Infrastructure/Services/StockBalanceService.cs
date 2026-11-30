using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockBalances;
using CSM.Application.Inventory.StockBalances.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class StockBalanceService : IStockBalanceService
{
    private readonly ApplicationDbContext _dbContext;

    public StockBalanceService(
        ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyCollection<StockBalanceResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        Guid? materialId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanRead(actor);

        var query = BuildQuery();


if (!IsSuperAdmin(actor))
{
    var companyId = GetActorCompanyId(actor);

    query = query.Where(
        x => x.CompanyId == companyId);
}

if (!IsSuperAdmin(actor))
{
    var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
        _dbContext,
        actor,
        GetActorCompanyId(actor),
        cancellationToken);

    if (assignedSiteIds.Count > 0)
    {
        query = query.Where(
            x => assignedSiteIds.Contains(x.ConstructionSiteId));
    } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
}


        if (constructionSiteId.HasValue)
        {
            query = query.Where(
                x => x.ConstructionSiteId ==
                    constructionSiteId.Value);
        }

        if (materialId.HasValue)
        {
            query = query.Where(
                x => x.MaterialId ==
                    materialId.Value);
        }

        var records = await query
            .OrderBy(x => x.ConstructionSite.Name)
            .ThenBy(x => x.Material.Name)
            .ToListAsync(cancellationToken);

        return records
            .Select(Map)
            .ToArray();
    }

    public async Task<StockBalanceResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockItemId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        EnsureCanManage(actor);

        var record = await BuildQuery()
            .SingleOrDefaultAsync(
                x => x.Id == stockItemId,
                cancellationToken)
            ?? throw new StockBalanceManagementException(
                "Stock balance was not found.");

        EnsureCompanyAccess(
            actor,
            record.CompanyId);

        await EnsureSiteAccessAsync(
            actor,
            record.ConstructionSiteId,
            cancellationToken);

        return Map(record);
    }

    private IQueryable<StockItem> BuildQuery()
    {
        return _dbContext.StockItems
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .Include(x => x.Material);
    }

    private async Task<User> GetActorAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new StockBalanceManagementException(
                "Authenticated user was not found.");
    }

    private async Task EnsureSiteAccessAsync(
        User actor,
        Guid constructionSiteId,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue)
        {
            throw new StockBalanceManagementException(
                "Current user is not assigned to a company.");
        }

        var site = await _dbContext.ConstructionSites
            .AsNoTracking()
            .Where(x => x.Id == constructionSiteId && x.IsActive && !x.IsDeleted)
            .Select(x => new
            {
                x.Id,
                x.CompanyId
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (site == null ||
            site.CompanyId != actor.CompanyId.Value)
        {
            throw new StockBalanceManagementException(
                "You are not authorized to access this construction site.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                site.CompanyId,
                site.Id,
                cancellationToken))
        {
            throw new StockBalanceManagementException(
                "You are not assigned to this construction site.");
        }
    }

    private static void EnsureCanManage(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.Storekeeper) ||
            HasRole(actor, AppRoles.ProcurementOfficer) ||
            HasRole(actor, AppRoles.SiteManager))
        {
            return;
        }

        throw new StockBalanceManagementException(
            "You are not authorized to access stock balances.");
    }


private static void EnsureCanRead(User actor)
{
    if (IsSuperAdmin(actor) ||
        HasRole(actor, AppRoles.CompanyAdmin) ||
        HasRole(actor, AppRoles.Accountant) ||
        HasRole(actor, AppRoles.Storekeeper) ||
        HasRole(actor, AppRoles.ProcurementOfficer) ||
        HasRole(actor, AppRoles.SiteManager) ||
        HasRole(actor, AppRoles.Supervisor))
    {
        return;
    }

    throw new StockBalanceManagementException(
        "You are not authorized to view stock balances.");
}

    private static void EnsureCompanyAccess(
        User actor,
        Guid companyId)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != companyId)
        {
            throw new StockBalanceManagementException(
                "You are not authorized to access this stock balance.");
        }
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new StockBalanceManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
    }

    private static bool IsSuperAdmin(User actor)
    {
        return HasRole(
            actor,
            AppRoles.SuperAdmin);
    }

    private static bool HasRole(
        User actor,
        string roleName)
    {
        return actor.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                string.Equals(
                    x.Role.Name,
                    roleName,
                    StringComparison.OrdinalIgnoreCase));
    }

    private static StockBalanceResponse Map(
        StockItem record)
    {
        return new StockBalanceResponse
        {
            StockItemId =
                record.Id,

            ConstructionSiteId =
                record.ConstructionSiteId,

            SiteName =
                record.ConstructionSite.Name,

            MaterialId =
                record.MaterialId,

            MaterialCode =
                record.Material.MaterialCode,

            MaterialName =
                record.Material.Name,

            UnitOfMeasure =
                record.Material.UnitOfMeasure,

            QuantityOnHand =
                record.QuantityOnHand,

            QuantityReserved =
                record.QuantityReserved,

            AvailableQuantity =
                record.QuantityOnHand -
                record.QuantityReserved,

            ReorderLevel =
                record.ReorderLevel,

            MaximumStockLevel =
                record.MaximumStockLevel,

            AverageUnitCost =
                record.AverageUnitCost,

            StorageLocation =
                record.StorageLocation
        };
    }
}
