using CSM.Application.Common.Dtos;
using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockBalances;
using CSM.Application.Inventory.StockBalances.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;

using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class StockBalanceService : IStockBalanceService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public StockBalanceService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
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

        await EnsureCanReadAsync(currentUserId, cancellationToken);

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
            x => (x.ConstructionSiteId.HasValue && assignedSiteIds.Contains(x.ConstructionSiteId.Value)));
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
            .OrderBy(x => x.ConstructionSite == null ? "Company" : x.ConstructionSite.Name)
            .ThenBy(x => x.Material.Name)
            .ToListAsync(cancellationToken);

        return records
            .Select(Map)
            .ToArray();
    }

    public async Task<PagedResponse<StockBalanceResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        Guid? materialId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        bool companyOnly = false)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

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
            x => (x.ConstructionSiteId.HasValue && assignedSiteIds.Contains(x.ConstructionSiteId.Value)));
    } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
}


        if (companyOnly && constructionSiteId.HasValue)
        {
            throw new StockBalanceManagementException(
                "Company-only scope cannot be combined with a construction site.");
        }

        // Explicit company inventory authorization.
        if (companyOnly && !IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue ||
                !await UserSiteScope.HasAccessToSiteAsync(
                    _dbContext,
                    actor,
                    actor.CompanyId.Value,
                    null,
                    cancellationToken))
            {
                throw new StockBalanceManagementException(
                    "Company inventory is outside your authorized scope.",
                    ManagementErrorType.Forbidden);
            }
        }

        if (companyOnly)
        {
            query = query.Where(
                x => x.ConstructionSiteId == null);
        }
        else if (constructionSiteId.HasValue)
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

        var totalCount = await query.CountAsync(cancellationToken);
        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        var skip = (int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue);

        var records = await query
            .OrderBy(x => x.ConstructionSite == null ? "Company" : x.ConstructionSite.Name)
            .ThenBy(x => x.Material.Name)
            .ThenBy(x => x.Id)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var responses = records.Select(Map).ToArray();

        return new PagedResponse<StockBalanceResponse>(
            responses,
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<StockBalanceResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockItemId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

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
        Guid? constructionSiteId,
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

        // Null identifies company-level inventory.
        if (!constructionSiteId.HasValue)
        {
            if (!await UserSiteScope.HasAccessToSiteAsync(
                    _dbContext,
                    actor,
                    actor.CompanyId.Value,
                    null,
                    cancellationToken))
            {
                throw new StockBalanceManagementException(
                    "Company inventory is outside your assigned site scope.");
            }

            return;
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

    private async Task EnsureCanReadAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Procurement_Inventory_View.ToString(),
                cancellationToken))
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
            CompanyId = record.CompanyId,

            StockItemId =
                record.Id,

            ConstructionSiteId =
                record.ConstructionSiteId,

            SiteName =
                record.ConstructionSite?.Name ?? "Company",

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
