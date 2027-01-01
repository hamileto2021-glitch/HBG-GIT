using CSM.Application.Common.Dtos;
using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockMovements;
using CSM.Application.Inventory.StockMovements.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class StockMovementService : IStockMovementService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public StockMovementService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<StockMovementResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        Guid? materialId = null,
        StockMovementType? movementType = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        ValidateDateRange(
            fromUtc,
            toUtc);

        var query = BuildQuery();

        if (!IsSuperAdmin(actor))
        {
            var companyId =
                GetActorCompanyId(actor);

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
                query = query.Where(x => (x.StockItem.ConstructionSiteId.HasValue && assignedSiteIds.Contains(x.StockItem.ConstructionSiteId.Value)));
            } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        if (constructionSiteId.HasValue)
        {
            query = query.Where(
                x =>
                    x.StockItem.ConstructionSiteId ==
                    constructionSiteId.Value);
        }

        if (materialId.HasValue)
        {
            query = query.Where(
                x =>
                    x.StockItem.MaterialId ==
                    materialId.Value);
        }

        if (movementType.HasValue)
        {
            query = query.Where(
                x =>
                    x.MovementType ==
                    movementType.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(
                x =>
                    x.MovementDateUtc >=
                    fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(
                x =>
                    x.MovementDateUtc <=
                    toUtc.Value);
        }

        var records = await query
            .OrderByDescending(
                x => x.MovementDateUtc)
            .ThenByDescending(
                x => x.CreatedAtUtc)
            .ToListAsync(
                cancellationToken);

        return records
            .Select(record => Map(record))
            .ToArray();
    }

    public async Task<PagedResponse<StockMovementResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        Guid? materialId = null,
        StockMovementType? movementType = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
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

        ValidateDateRange(
            fromUtc,
            toUtc);

        var query = BuildQuery();

        if (!IsSuperAdmin(actor))
        {
            var companyId =
                GetActorCompanyId(actor);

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
                query = query.Where(x => (x.StockItem.ConstructionSiteId.HasValue && assignedSiteIds.Contains(x.StockItem.ConstructionSiteId.Value)));
            } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        if (companyOnly && constructionSiteId.HasValue)
        {
            throw new StockMovementManagementException(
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
                throw new StockMovementManagementException(
                    "Company inventory is outside your authorized scope.",
                    ManagementErrorType.Forbidden);
            }
        }

        if (companyOnly)
        {
            query = query.Where(
                x => x.StockItem.ConstructionSiteId == null);
        }
        else if (constructionSiteId.HasValue)
        {
            query = query.Where(
                x =>
                    x.StockItem.ConstructionSiteId ==
                    constructionSiteId.Value);
        }

        if (materialId.HasValue)
        {
            query = query.Where(
                x =>
                    x.StockItem.MaterialId ==
                    materialId.Value);
        }

        if (movementType.HasValue)
        {
            query = query.Where(
                x =>
                    x.MovementType ==
                    movementType.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(
                x =>
                    x.MovementDateUtc >=
                    fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(
                x =>
                    x.MovementDateUtc <=
                    toUtc.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        var skip = (int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue);

        var records = await query
            .OrderByDescending(x => x.MovementDateUtc)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var responses = records
            .Select(record => Map(record))
            .ToArray();

        return new PagedResponse<StockMovementResponse>(
            responses,
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<StockMovementResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockMovementId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var record = await BuildQuery()
            .SingleOrDefaultAsync(
                x => x.Id == stockMovementId,
                cancellationToken)
            ?? throw new StockMovementManagementException(
                "Stock movement was not found.");

        EnsureCompanyAccess(
            actor,
            record.CompanyId);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                record.CompanyId,
                record.StockItem.ConstructionSiteId,
                cancellationToken))
        {
            throw new StockMovementManagementException(
                "You are not assigned to this construction site.");
        }

        string? moveFrom = null;
        string? moveTo = null;

        if (record.ReferenceType == "StockTransfer")
        {
            if (record.MovementType == StockMovementType.TransferOut)
            {
                moveFrom = record.StockItem.ConstructionSite?.Name ?? "Company";

                moveTo = await _dbContext.StockMovements
                    .AsNoTracking()
                    .Include(x => x.StockItem)
                        .ThenInclude(x => x.ConstructionSite)
                    .Where(x =>
                        x.ReferenceId == record.Id &&
                        !x.IsDeleted &&
                        !x.StockItem.IsDeleted &&
                        x.CompanyId == record.CompanyId &&
                        x.StockItem.CompanyId == record.CompanyId &&
                        x.StockItem.MaterialId == record.StockItem.MaterialId &&
                        x.ReferenceType == "StockTransfer" &&
                        x.MovementType == StockMovementType.TransferIn &&
                        x.Quantity == record.Quantity)
                    .Select(x => x.StockItem.ConstructionSite == null ? "Company" : x.StockItem.ConstructionSite.Name)
                    .FirstOrDefaultAsync(cancellationToken);
            }
            else if (record.MovementType == StockMovementType.TransferIn &&
                     record.ReferenceId.HasValue)
            {
                var source = await _dbContext.StockMovements
                    .AsNoTracking()
                    .Include(x => x.StockItem)
                        .ThenInclude(x => x.ConstructionSite)
                    .FirstOrDefaultAsync(
                        x =>
                            x.Id == record.ReferenceId.Value &&
                            !x.IsDeleted &&
                            !x.StockItem.IsDeleted &&
                            x.CompanyId == record.CompanyId &&
                            x.StockItem.CompanyId == record.CompanyId &&
                            x.StockItem.MaterialId == record.StockItem.MaterialId &&
                            x.ReferenceType == "StockTransfer" &&
                            x.MovementType == StockMovementType.TransferOut &&
                            x.Quantity == record.Quantity,
                        cancellationToken);

                moveFrom = source == null ? null : source.StockItem.ConstructionSite?.Name ?? "Company";
                moveTo = record.StockItem.ConstructionSite?.Name ?? "Company";
            }
        }

        return Map(record, moveFrom, moveTo);
    }

    private IQueryable<StockMovement> BuildQuery()
    {
        return _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material);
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
            ?? throw new StockMovementManagementException(
                "Authenticated user was not found.");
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

        throw new StockMovementManagementException(
            "You are not authorized to view stock movements.");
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
            throw new StockMovementManagementException(
                "You are not authorized to access this stock movement.");
        }
    }

    private static Guid GetActorCompanyId(
        User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new StockMovementManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
    }

    private static bool IsSuperAdmin(
        User actor)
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

    private static void ValidateDateRange(
        DateTime? fromUtc,
        DateTime? toUtc)
    {
        if (fromUtc.HasValue &&
            toUtc.HasValue &&
            fromUtc.Value > toUtc.Value)
        {
            throw new StockMovementManagementException(
                "'fromUtc' cannot be later than 'toUtc'.");
        }
    }

    private static StockMovementResponse Map(
        StockMovement record,
        string? moveFrom = null,
        string? moveTo = null)
    {
        return new StockMovementResponse
        {
            Id = record.Id,

            StockItemId =
                record.StockItemId,

            ConstructionSiteId =
                record.StockItem.ConstructionSiteId,

            SiteName =
                record.StockItem.ConstructionSite?.Name ?? "Company",

                MoveFrom = moveFrom,
                MoveTo = moveTo,

            MaterialId =
                record.StockItem.MaterialId,

            MaterialCode =
                record.StockItem.Material.MaterialCode,

            MaterialName =
                record.StockItem.Material.Name,

            UnitOfMeasure =
                record.StockItem.Material.UnitOfMeasure,

            MovementType =
                record.MovementType,

            MovementDateUtc =
                record.MovementDateUtc,

            Quantity =
                record.Quantity,

            StockBalanceBefore =
                record.StockBalanceBefore,

            StockBalanceAfter =
                record.StockBalanceAfter,

            UnitCost =
                record.UnitCost,

            TotalCost =
                record.UnitCost.HasValue
                    ? record.Quantity *
                      record.UnitCost.Value
                    : null,

            ReferenceType =
                record.ReferenceType,

            ReferenceId =
                record.ReferenceId,

            ReferenceNumber =
                record.ReferenceNumber,

            Remarks =
                record.Remarks
        };
    }
}
