using System.Data;
using CSM.Application.Common.Dtos;
using CSM.Domain.Enums;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Application.Common.Security;
using Microsoft.EntityFrameworkCore;
using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockAdjustments;
using CSM.Application.Inventory.StockAdjustments.Dtos;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;

namespace CSM.Infrastructure.Services;

public sealed class StockAdjustmentService
    : IStockAdjustmentService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public StockAdjustmentService(
        ApplicationDbContext dbContext,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<List<StockAdjustmentResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Where(x => x.ReferenceType == "StockAdjustment");

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == actor.CompanyId);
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

        var records = await query
            .OrderByDescending(x => x.MovementDateUtc)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return records
            .Select(x => new StockAdjustmentResponse
            {
                MovementId = x.Id,

                StockItemId = x.StockItemId,

                MaterialId = x.StockItem.MaterialId,
                MaterialCode = x.StockItem.Material.MaterialCode,
                MaterialName = x.StockItem.Material.Name,
                UnitOfMeasure = x.StockItem.Material.UnitOfMeasure,

                ConstructionSiteId = x.StockItem.ConstructionSiteId,
                ConstructionSiteName = x.StockItem.ConstructionSite?.Name ?? "Company",

                Increase = x.MovementType == StockMovementType.AdjustmentIncrease,

                Quantity = x.Quantity,
                UnitCost = x.UnitCost ?? 0m,

                QuantityBefore = x.StockBalanceBefore ?? 0m,
                QuantityAfter = x.StockBalanceAfter ?? 0m,

                AdjustmentDateUtc = x.MovementDateUtc,
                AdjustmentNumber = x.ReferenceNumber ?? string.Empty,

                Reason = x.Remarks ?? string.Empty,
                ApprovedBy = null,
                Remarks = x.Remarks
            })
            .ToList();
    }

    public async Task<PagedResponse<StockAdjustmentResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        bool companyOnly = false)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Where(x => x.ReferenceType == "StockAdjustment");

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == actor.CompanyId);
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
            throw new StockAdjustmentManagementException(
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
                throw new StockAdjustmentManagementException(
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
            query = query.Where(x => x.StockItem.ConstructionSiteId == constructionSiteId.Value);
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
            .Select(x => new StockAdjustmentResponse
            {
                MovementId = x.Id,

                StockItemId = x.StockItemId,

                MaterialId = x.StockItem.MaterialId,
                MaterialCode = x.StockItem.Material.MaterialCode,
                MaterialName = x.StockItem.Material.Name,
                UnitOfMeasure = x.StockItem.Material.UnitOfMeasure,

                ConstructionSiteId = x.StockItem.ConstructionSiteId,
                ConstructionSiteName = x.StockItem.ConstructionSite?.Name ?? "Company",

                Increase = x.MovementType == StockMovementType.AdjustmentIncrease,

                Quantity = x.Quantity,
                UnitCost = x.UnitCost ?? 0m,

                QuantityBefore = x.StockBalanceBefore ?? 0m,
                QuantityAfter = x.StockBalanceAfter ?? 0m,

                AdjustmentDateUtc = x.MovementDateUtc,
                AdjustmentNumber = x.ReferenceNumber ?? string.Empty,

                Reason = x.Remarks ?? string.Empty,
                ApprovedBy = null,
                Remarks = x.Remarks
            })
            .ToList();

        return new PagedResponse<StockAdjustmentResponse>(
            responses,
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<StockAdjustmentResponse> CreateAsync(
    Guid currentUserId,
    CreateStockAdjustmentRequest request,
    CancellationToken cancellationToken = default)
{
    var actor = await GetActorAsync(
        currentUserId,
        cancellationToken);

    await EnsureCanAdjustAsync(currentUserId, cancellationToken);

    ValidateRequest(request);

        var siteId = request.ConstructionSiteId;
        Guid companyId;

        if (siteId.HasValue)
        {
            var site = await _dbContext.ConstructionSites
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.Id == siteId.Value &&
                         !x.IsDeleted,
                    cancellationToken)
                ?? throw new StockAdjustmentManagementException(
                    "Construction site was not found.");

            companyId = site.CompanyId;

            if (!site.IsActive ||
                site.Status is SiteStatus.Completed or SiteStatus.Closed)
            {
                throw new StockAdjustmentManagementException(
                    "The construction site is not operational.");
            }
        }
        else if (IsSuperAdmin(actor))
        {
            if (!request.CompanyId.HasValue ||
                request.CompanyId.Value == Guid.Empty)
            {
                throw new StockAdjustmentManagementException(
                    "SuperAdmin must select a company.");
            }

            companyId = request.CompanyId.Value;
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        if (request.CompanyId.HasValue &&
            request.CompanyId.Value != companyId)
        {
            throw new StockAdjustmentManagementException(
                "The selected company does not match the stock scope.");
        }

        EnsureCompanyAccess(actor, companyId);

        if (!await _dbContext.Companies.AnyAsync(
                x => x.Id == companyId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken))
        {
            throw new StockAdjustmentManagementException(
                "The selected company is unavailable or inactive.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                siteId,
                cancellationToken))
        {
            throw new StockAdjustmentManagementException(
                "The selected inventory scope is outside your authorization.");
        }



    string normalizedAdjustmentNumber = string.Empty;

    var strategy =
        _dbContext.Database.CreateExecutionStrategy();

    Guid movementId = Guid.Empty;

decimal quantityBefore = 0m;
decimal quantityAfter = 0m;

    await strategy.ExecuteAsync(
        async () =>
        {
            await using var transaction =
                await _dbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable,
                        cancellationToken);

            try
            {
                var stockItem =
                    await _dbContext.StockItems
                        .Include(x => x.Material)
                        .Include(x => x.ConstructionSite)
                        .SingleOrDefaultAsync(
                            x =>
                                x.CompanyId == companyId &&
                                x.ConstructionSiteId ==
                                    request.ConstructionSiteId &&
                                !x.IsDeleted &&
                                x.MaterialId ==
                                    request.MaterialId,
                            cancellationToken)
                    ?? throw new StockAdjustmentManagementException(
                        "Stock item was not found.");

                EnsureCompanyAccess(
                    actor,
                    stockItem.CompanyId);

                if (stockItem.ConstructionSiteId.HasValue &&
                        (stockItem.ConstructionSite is null ||
                         !stockItem.ConstructionSite.IsActive ||
                         stockItem.ConstructionSite.Status is
                             SiteStatus.Completed or SiteStatus.Closed))
                {
                    throw new StockAdjustmentManagementException(
                        "Stock cannot be adjusted at inactive, completed or closed construction sites.");
                }

                if (!await UserSiteScope.HasAccessToSiteAsync(
                        _dbContext,
                        actor,
                        stockItem.CompanyId,
                        stockItem.ConstructionSiteId,
                        cancellationToken))
                {
                    throw new StockAdjustmentManagementException(
                        "You are not assigned to this construction site's stock scope.");
                }

                var adjustmentDateUtc = DateTime.SpecifyKind(
                    request.AdjustmentDateUtc,
                    DateTimeKind.Utc);
                var adjustmentYear = adjustmentDateUtc.Year;
                var numberPrefix = $"ADJ-{adjustmentYear}-";

                var existingCodes = await _dbContext.StockMovements
                    .IgnoreQueryFilters()
                    .Where(x =>
                        x.CompanyId == stockItem.CompanyId &&
                        x.ReferenceType == "StockAdjustment" &&
                        x.ReferenceNumber != null &&
                        x.ReferenceNumber.StartsWith(numberPrefix))
                    .Select(x => x.ReferenceNumber!)
                    .ToListAsync(cancellationToken);

                long existingMaximum = 0;
                foreach (var code in existingCodes)
                {
                    if (code.Length > numberPrefix.Length &&
                        long.TryParse(
                            code.AsSpan(numberPrefix.Length),
                            out var parsed) &&
                        parsed > existingMaximum)
                    {
                        existingMaximum = parsed;
                    }
                }

                normalizedAdjustmentNumber = await _numberGenerator.NextAsync(
                    stockItem.CompanyId,
                    "StockAdjustment",
                    "ADJ",
                    adjustmentYear,
                    existingMaximum,
                    cancellationToken);





                                quantityBefore = stockItem.QuantityOnHand;

                var adjustmentUnitCost = request.Increase
                    ? request.UnitCost ?? stockItem.AverageUnitCost
                    : stockItem.AverageUnitCost;

                if (request.Increase)
                {
                    var existingInventoryValue =
                        quantityBefore * stockItem.AverageUnitCost;

                    var addedInventoryValue =
                        request.Quantity * adjustmentUnitCost;

                    stockItem.QuantityOnHand += request.Quantity;

                    stockItem.AverageUnitCost =
                        (existingInventoryValue + addedInventoryValue) /
                        stockItem.QuantityOnHand;
                }
                else
                {
                    var available =
                        stockItem.QuantityOnHand -
                        stockItem.QuantityReserved;

                    if (available < request.Quantity)
                    {
                        throw new StockAdjustmentManagementException(
                            "Insufficient available stock.");
                    }

                    stockItem.QuantityOnHand -= request.Quantity;
                }

                quantityAfter = stockItem.QuantityOnHand;

                var movement = new StockMovement
                {
                    CompanyId = stockItem.CompanyId,
                    StockItemId = stockItem.Id,

                    MovementType = request.Increase
                        ? StockMovementType.AdjustmentIncrease
                        : StockMovementType.AdjustmentDecrease,

                    MovementDateUtc = request.AdjustmentDateUtc,

                    Quantity = request.Quantity,

                    // ADD THESE TWO LINES
                    StockBalanceBefore = quantityBefore,
                    StockBalanceAfter = quantityAfter,

                    UnitCost = adjustmentUnitCost,

                    ReferenceType = "StockAdjustment",
                    ReferenceNumber = normalizedAdjustmentNumber,

                    Remarks = $"Reason: {request.Reason}" +
                              (string.IsNullOrWhiteSpace(request.Remarks)
                                  ? string.Empty
                                  : Environment.NewLine + request.Remarks)
                };

                _dbContext.StockMovements.Add(
                    movement);

                await _dbContext.SaveChangesAsync(
                    cancellationToken);

                movementId = movement.Id;

                await transaction.CommitAsync(
                    cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(
                    cancellationToken);

                throw;
            }
        });

    return await GetResponseAsync(
        movementId,
        quantityBefore,
        quantityAfter,
        request.Reason,
        request.ApprovedBy,
        request.Remarks,
        cancellationToken);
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
            ?? throw new StockAdjustmentManagementException(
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
            return;

        throw new StockAdjustmentManagementException(
            "You are not authorized to view stock adjustments.");
    }

    private async Task EnsureCanAdjustAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Procurement_Inventory_Adjust.ToString(),
                cancellationToken))
            return;

        throw new StockAdjustmentManagementException(
            "You are not authorized to manage stock adjustments.");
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
            throw new StockAdjustmentManagementException(
                "You are not authorized to access this company.");
        }
    }

    private static Guid GetActorCompanyId(
        User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new StockAdjustmentManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
    }

    private static bool IsSuperAdmin(
        User user)
    {
        return HasRole(
            user,
            AppRoles.SuperAdmin);
    }

    private static bool HasRole(
        User user,
        string roleName)
    {
        return user.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                x.Role.Name.Equals(
                    roleName,
                    StringComparison.OrdinalIgnoreCase));
    }


    private static void ValidateRequest(
        CreateStockAdjustmentRequest request)
    {
        if (request.ConstructionSiteId == Guid.Empty ||
            request.CompanyScope == request.ConstructionSiteId.HasValue)
        {
            throw new StockAdjustmentManagementException(
                "Select either company inventory or a valid construction site.");
        }

        if (request.MaterialId == Guid.Empty)
        {
            throw new StockAdjustmentManagementException(
                "Material is required.");
        }

        if (request.Quantity <= 0)
        {
            throw new StockAdjustmentManagementException(
                "Quantity must be greater than zero.");
        }

        if (request.UnitCost.HasValue &&
            request.UnitCost.Value < 0m)
        {
            throw new StockAdjustmentManagementException(
                "Unit cost cannot be negative.");
        }

        if (string.IsNullOrWhiteSpace(
            request.Reason))
        {
            throw new StockAdjustmentManagementException(
                "Reason is required.");
        }
    }

    private async Task<StockAdjustmentResponse> GetResponseAsync(
        Guid movementId,
        decimal quantityBefore,
        decimal quantityAfter,
        string reason,
        string? approvedBy,
        string? remarks,
        CancellationToken cancellationToken)
{
    var movement =
        await _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .SingleOrDefaultAsync(
                x => x.Id == movementId,
                cancellationToken)
        ?? throw new StockAdjustmentManagementException(
            "Stock adjustment was not found.");

    return new StockAdjustmentResponse
    {
        MovementId = movement.Id,

        StockItemId = movement.StockItemId,

        MaterialId = movement.StockItem.MaterialId,

        MaterialCode = movement.StockItem.Material.MaterialCode,

        MaterialName = movement.StockItem.Material.Name,

        UnitOfMeasure = movement.StockItem.Material.UnitOfMeasure,

        ConstructionSiteId =
            movement.StockItem.ConstructionSiteId,

        ConstructionSiteName =
            movement.StockItem.ConstructionSite?.Name ?? "Company",

        Increase =
            movement.MovementType ==
            StockMovementType.AdjustmentIncrease,

        Quantity = movement.Quantity,

        UnitCost =
            movement.UnitCost ??
            movement.StockItem.AverageUnitCost,

        QuantityBefore = quantityBefore,

QuantityAfter = quantityAfter,

        AdjustmentDateUtc =
            movement.MovementDateUtc,

        AdjustmentNumber =
            movement.ReferenceNumber ??
            string.Empty,

        Reason = reason,

        ApprovedBy = approvedBy,

        Remarks = remarks
    };
}

}
