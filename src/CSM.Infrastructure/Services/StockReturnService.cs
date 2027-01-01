using CSM.Application.Common.Dtos;
using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockReturns;
using CSM.Application.Inventory.StockReturns.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class StockReturnService : IStockReturnService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public StockReturnService(
        ApplicationDbContext dbContext,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<StockReturnResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanReadAsync(currentUserId, cancellationToken);



        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Where(x => x.MovementType == StockMovementType.Return)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == actor.CompanyId);
        }

        if (!IsSuperAdmin(actor))
        {
            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                actor.CompanyId ?? throw new StockReturnManagementException(
                                "Your user account is not assigned to a company."),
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
            .ToListAsync(cancellationToken);

        return records.Select(Map).ToList();
    }

    public async Task<PagedResponse<StockReturnResponse>> GetPagedAsync(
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
            .Where(x => x.MovementType == StockMovementType.Return)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == actor.CompanyId);
        }

        if (!IsSuperAdmin(actor))
        {
            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                actor.CompanyId ?? throw new StockReturnManagementException(
                                "Your user account is not assigned to a company."),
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
            throw new StockReturnManagementException(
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
                throw new StockReturnManagementException(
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

        var responses = records.Select(Map).ToList();

        return new PagedResponse<StockReturnResponse>(
            responses,
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<StockReturnResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockReturnId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanReadAsync(currentUserId, cancellationToken);



        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Where(x =>
                x.Id == stockReturnId &&
                x.MovementType == StockMovementType.Return)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == actor.CompanyId);
        }

        var movement = await query.SingleOrDefaultAsync(cancellationToken)
            ?? throw new StockReturnManagementException("Stock return was not found.", ManagementErrorType.NotFound);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                movement.CompanyId,
                movement.StockItem.ConstructionSiteId,
                cancellationToken))
        {
            throw new StockReturnManagementException(
                "You are not assigned to this construction site's stock scope.");
        }

        return Map(movement);
    }

    public async Task<StockReturnResponse> CreateAsync(
        Guid currentUserId,
        CreateStockReturnRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanAdjustAsync(currentUserId, cancellationToken);

        ValidateRequest(request);

var strategy =
            _dbContext.Database.CreateExecutionStrategy();

        Guid returnMovementId = Guid.Empty;
        Guid stockItemId = Guid.Empty;
        Guid? constructionSiteId = null;
        Guid materialId = Guid.Empty;

        string siteName = string.Empty;
        string materialCode = string.Empty;
        string materialName = string.Empty;
        string unitOfMeasure = string.Empty;

        decimal originalIssuedQuantity = 0m;
        decimal previouslyReturnedQuantity = 0m;
        decimal remainingReturnableQuantity = 0m;
        decimal quantityBefore = 0m;
        decimal quantityAfter = 0m;
        decimal unitCost = 0m;
        string generatedNumber = string.Empty;

        await strategy.ExecuteAsync(
            async () =>
            {
                await using var transaction =
                    await _dbContext.Database
                        .BeginTransactionAsync(
                            System.Data.IsolationLevel.Serializable,
                            cancellationToken);

                try
                {
                    var originalIssueQuery = _dbContext.StockMovements.AsQueryable();

                    if (IsSuperAdmin(actor))
                        originalIssueQuery = originalIssueQuery.IgnoreQueryFilters();

                    var originalIssue =
                        await originalIssueQuery
                            .Include(x => x.StockItem)
                                .ThenInclude(x =>
                                    x.ConstructionSite)
                            .Include(x => x.StockItem)
                                .ThenInclude(x =>
                                    x.Material)
                            .SingleOrDefaultAsync(
                                x =>
                                    x.Id == request.OriginalIssueMovementId &&
                                    !x.IsDeleted &&
                                    !x.StockItem.IsDeleted,
                                cancellationToken)
                        ?? throw new StockReturnManagementException(
                            "Original stock issue movement was not found.");

                    if (originalIssue.MovementType !=
                        StockMovementType.Issue)
                    {
                        throw new StockReturnManagementException(
                            "The selected stock movement is not an issue.");
                    }

                    EnsureCompanyAccess(
                        actor,
                        originalIssue.CompanyId);

                    if (!await UserSiteScope.HasAccessToSiteAsync(
                            _dbContext,
                            actor,
                            originalIssue.CompanyId,
                            originalIssue.StockItem.ConstructionSiteId,
                            cancellationToken))
                    {
                        throw new StockReturnManagementException(
                            "You are not assigned to this construction site's stock scope.");
                    }

                    var stockItem =
                        originalIssue.StockItem;

                    if (stockItem.CompanyId !=
                        originalIssue.CompanyId)
                    {
                        throw new StockReturnManagementException(
                            "The stock item does not belong to the original issue company.");
                    }

                    if (stockItem.ConstructionSiteId.HasValue &&
                        (stockItem.ConstructionSite is null ||
                         !stockItem.ConstructionSite.IsActive ||
                         stockItem.ConstructionSite.Status is
                             SiteStatus.Completed or SiteStatus.Closed))
                    {
                        throw new StockReturnManagementException(
                            "Stock cannot be returned to inactive, completed or closed construction sites.");
                    }

                    var directReturnsQuery = _dbContext.StockMovements.AsQueryable();
                    var allocationsQuery = _dbContext.DailyMaterialUsages.AsQueryable();

                    if (IsSuperAdmin(actor))
                    {
                        directReturnsQuery = directReturnsQuery.IgnoreQueryFilters();
                        allocationsQuery = allocationsQuery.IgnoreQueryFilters();
                    }

                    previouslyReturnedQuantity =
                        await directReturnsQuery
                            .Where(x =>
                                x.CompanyId == originalIssue.CompanyId &&
                                x.MovementType == StockMovementType.Return &&
                                x.ReferenceType == "StockReturn" &&
                                x.ReferenceId == originalIssue.Id)
                            .SumAsync(
                                x => (decimal?)x.Quantity,
                                cancellationToken) ?? 0m;

                    var dailyUsageQuery = allocationsQuery
                        .Where(x =>
                            x.CompanyId == originalIssue.CompanyId &&
                            x.StockIssueMovementId == originalIssue.Id &&
                            !x.IsDeleted);

                    var usedInDailyUsage =
                        await dailyUsageQuery
                            .SumAsync(
                                x => (decimal?)x.QuantityUsed,
                                cancellationToken) ?? 0m;

                    var returnedInDailyUsage =
                        await dailyUsageQuery
                            .SumAsync(
                                x => (decimal?)x.QuantityReturned,
                                cancellationToken) ?? 0m;

                    originalIssuedQuantity =
                        originalIssue.Quantity;

                    var availableToReturn =
                        originalIssuedQuantity -
                        usedInDailyUsage -
                        returnedInDailyUsage -
                        previouslyReturnedQuantity;

                    if (availableToReturn < 0m)
                    {
                        availableToReturn = 0m;
                    }

                    if (request.Quantity >
                        availableToReturn)
                    {
                        throw new StockReturnManagementException(
                            "Return quantity exceeds the remaining returnable quantity for the original issue.");
                    }

                    var returnDateUtc = DateTime.SpecifyKind(
                        request.ReturnDateUtc,
                        DateTimeKind.Utc);

                    var returnYear = returnDateUtc.Year;
                    var numberPrefix = $"RET-{returnYear}-";

                    var existingCodes = await _dbContext.StockMovements
                        .IgnoreQueryFilters()
                        .Where(x =>
                            x.CompanyId == originalIssue.CompanyId &&
                            x.MovementType == StockMovementType.Return &&
                            x.ReferenceType == "StockReturn" &&
                            x.ReferenceNumber != null &&
                            x.ReferenceNumber.StartsWith(numberPrefix))
                        .Select(x => x.ReferenceNumber)
                        .ToListAsync(cancellationToken);

                    long existingMaximum = 0;
                    foreach (var code in existingCodes)
                    {
                        if (!string.IsNullOrEmpty(code) &&
                            code.Length > numberPrefix.Length &&
                            long.TryParse(code.AsSpan(numberPrefix.Length), out var parsed) &&
                            parsed > existingMaximum)
                        {
                            existingMaximum = parsed;
                        }
                    }

                    generatedNumber = await _numberGenerator.NextAsync(
                        originalIssue.CompanyId,
                        "StockReturn",
                        "RET",
                        returnYear,
                        existingMaximum,
                        cancellationToken);

                    stockItemId =
                        stockItem.Id;

                    constructionSiteId =
                        stockItem.ConstructionSiteId;

                    materialId =
                        stockItem.MaterialId;

                    siteName = stockItem.ConstructionSite?.Name ?? "Company";

                    materialCode =
                        stockItem.Material.MaterialCode;

                    materialName =
                        stockItem.Material.Name;

                    unitOfMeasure =
                        stockItem.Material.UnitOfMeasure;

                    quantityBefore =
                        stockItem.QuantityOnHand;

                    unitCost =
                        originalIssue.UnitCost ??
                        stockItem.AverageUnitCost;

                    var existingInventoryValue =
                        quantityBefore * stockItem.AverageUnitCost;

                    var returnedInventoryValue =
                        request.Quantity * unitCost;

                    stockItem.QuantityOnHand +=
                        request.Quantity;

                    stockItem.AverageUnitCost =
                        (existingInventoryValue + returnedInventoryValue) /
                        stockItem.QuantityOnHand;

                    quantityAfter =
                        stockItem.QuantityOnHand;

                    remainingReturnableQuantity =
                        availableToReturn -
                        request.Quantity;

                    var movement =
                        new StockMovement
                        {
                            CompanyId =
                                originalIssue.CompanyId,

                            StockItemId =
                                stockItem.Id,

                            MovementType =
                                StockMovementType.Return,

                            MovementDateUtc =
                                returnDateUtc,

                            Quantity =
                                request.Quantity,

                            StockBalanceBefore =
                                quantityBefore,

                            StockBalanceAfter =
                                quantityAfter,

                            UnitCost =
                                unitCost,

                            ReferenceType =
                                "StockReturn",

                            ReferenceId =
                                originalIssue.Id,

                            ReferenceNumber = generatedNumber,

                            Remarks =
                                BuildRemarks(request)
                        };

                    _dbContext.StockMovements.Add(
                        movement);

                    var quantityToReconcile = request.Quantity;

                    var usagesToReconcile = await dailyUsageQuery
                        .Where(x => x.QuantityVariance > 0m)
                        .OrderBy(x => x.Date)
                        .ThenBy(x => x.Id)
                        .ToListAsync(cancellationToken);

                    foreach (var usage in usagesToReconcile)
                    {
                        if (quantityToReconcile <= 0m)
                            break;

                        var reconciledQuantity = Math.Min(
                            usage.QuantityVariance,
                            quantityToReconcile);

                        usage.QuantityVariance -= reconciledQuantity;
                        usage.RequiresSupervisorReview =
                            usage.QuantityVariance != 0m;

                        quantityToReconcile -= reconciledQuantity;
                    }

                    await _dbContext.SaveChangesAsync(
                        cancellationToken);

                    returnMovementId =
                        movement.Id;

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

        return new StockReturnResponse
        {
            Id =
                returnMovementId,

            OriginalIssueMovementId =
                request.OriginalIssueMovementId,

            StockItemId =
                stockItemId,

            ConstructionSiteId =
                constructionSiteId,

            SiteName =
                siteName,

            MaterialId =
                materialId,

            MaterialCode =
                materialCode,

            MaterialName =
                materialName,

            UnitOfMeasure =
                unitOfMeasure,

            OriginalIssuedQuantity =
                originalIssuedQuantity,

            PreviouslyReturnedQuantity =
                previouslyReturnedQuantity,

            ReturnedQuantity =
                request.Quantity,

            RemainingReturnableQuantity =
                remainingReturnableQuantity,

            UnitCost =
                unitCost,

            QuantityOnHandBefore =
                quantityBefore,

            QuantityOnHandAfter =
                quantityAfter,

            ReturnDateUtc =
                request.ReturnDateUtc,

            ReferenceNumber = generatedNumber,

            ReturnedBy =
                Clean(request.ReturnedBy),

            Reason =
                Clean(request.Reason),

            Remarks =
                Clean(request.Remarks)
        };
    }

    private StockReturnResponse Map(StockMovement movement)
    {
        var remarks = movement.Remarks ?? string.Empty;

        string? returnedBy = null;
        string? reason = null;
        string? note = null;

        foreach (var part in remarks.Split(
            " | ",
            StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("Returned By: "))
                returnedBy = part["Returned By: ".Length..];
            else if (part.StartsWith("Reason: "))
                reason = part["Reason: ".Length..];
            else
                note = part;
        }

        decimal originalIssued;
        decimal previouslyReturned;
        decimal remainingReturnable;
        Guid originalIssueMovementId;
        string referenceNumber;

        if (string.Equals(
            movement.ReferenceType,
            "DailyMaterialUsage",
            StringComparison.OrdinalIgnoreCase))
        {
            var usage = _dbContext.DailyMaterialUsages
                .AsNoTracking()
                .FirstOrDefault(x => x.Id == movement.ReferenceId);

            originalIssued = usage?.QuantityIssued ?? 0m;

            previouslyReturned = _dbContext.StockMovements
                .AsNoTracking()
                .Where(x =>
                    x.MovementType == StockMovementType.Return &&
                    x.ReferenceType == "DailyMaterialUsage" &&
                    x.ReferenceId == movement.ReferenceId &&
                    x.Id != movement.Id)
                .Sum(x => (decimal?)x.Quantity) ?? 0m;

            remainingReturnable = usage == null
                ? 0m
                : Math.Max(
                    0m,
                    usage.QuantityIssued -
                    usage.QuantityUsed -
                    previouslyReturned -
                    movement.Quantity);

            originalIssueMovementId = Guid.Empty;
            referenceNumber = usage?.UsageNumber
                ?? movement.ReferenceNumber
                ?? string.Empty;
        }
        else
        {
            var originalIssue = _dbContext.StockMovements
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefault(x => x.Id == movement.ReferenceId);

            originalIssued = originalIssue?.Quantity ?? 0m;

            previouslyReturned = originalIssue == null
                ? 0m
                : _dbContext.StockMovements
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(x =>
                        x.CompanyId == originalIssue.CompanyId &&
                        x.MovementType == StockMovementType.Return &&
                        x.ReferenceType == "StockReturn" &&
                        x.ReferenceId == movement.ReferenceId &&
                        x.Id != movement.Id)
                    .Sum(x => (decimal?)x.Quantity) ?? 0m;

            var dailyUsageQuery = _dbContext.DailyMaterialUsages
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(x =>
                    originalIssue != null &&
                    x.CompanyId == originalIssue.CompanyId &&
                    x.StockIssueMovementId == movement.ReferenceId &&
                    !x.IsDeleted);

            var usedInDailyUsage =
                dailyUsageQuery.Sum(x => (decimal?)x.QuantityUsed) ?? 0m;

            var returnedInDailyUsage =
                dailyUsageQuery.Sum(x => (decimal?)x.QuantityReturned) ?? 0m;

            previouslyReturned += returnedInDailyUsage;

            remainingReturnable = Math.Max(
                0m,
                originalIssued -
                usedInDailyUsage -
                previouslyReturned -
                movement.Quantity);

            originalIssueMovementId =
                movement.ReferenceId ?? Guid.Empty;

            referenceNumber =
                movement.ReferenceNumber ?? string.Empty;
        }

        return new StockReturnResponse
        {
            Id = movement.Id,
            OriginalIssueMovementId = originalIssueMovementId,
            StockItemId = movement.StockItemId,
            ConstructionSiteId = movement.StockItem.ConstructionSiteId,
            SiteName = movement.StockItem.ConstructionSite?.Name ?? "Company",
            MaterialId = movement.StockItem.MaterialId,
            MaterialCode = movement.StockItem.Material.MaterialCode,
            MaterialName = movement.StockItem.Material.Name,
            UnitOfMeasure = movement.StockItem.Material.UnitOfMeasure,

            OriginalIssuedQuantity = originalIssued,
            PreviouslyReturnedQuantity = previouslyReturned,
            ReturnedQuantity = movement.Quantity,
            RemainingReturnableQuantity = remainingReturnable,

            UnitCost = movement.UnitCost ?? 0m,
            QuantityOnHandBefore = movement.StockBalanceBefore ?? 0m,
            QuantityOnHandAfter = movement.StockBalanceAfter ?? 0m,
            ReturnDateUtc = movement.MovementDateUtc,
            ReferenceNumber = referenceNumber,
            ReturnedBy = returnedBy,
            Reason = reason,
            Remarks = note
        };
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
            ?? throw new StockReturnManagementException(
                "Current user was not found.");
    }

    private static void ValidateRequest(
        CreateStockReturnRequest request)
    {
        if (request.OriginalIssueMovementId ==
            Guid.Empty)
        {
            throw new StockReturnManagementException(
                "Original issue movement is required.");
        }

        if (request.Quantity <= 0m)
        {
            throw new StockReturnManagementException(
                "Return quantity must be greater than zero.");
        }

        if (request.ReturnDateUtc ==
            default)
        {
            throw new StockReturnManagementException(
                "Return date is required.");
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
            return;

        throw new StockReturnManagementException(
            "You are not authorized to view stock returns.");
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

        throw new StockReturnManagementException(
            "You are not authorized to manage stock returns.");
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
            throw new StockReturnManagementException(
                "You are not authorized to access this company stock.");
        }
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

    private static string? Clean(
        string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static string? BuildRemarks(
        CreateStockReturnRequest request)
    {
        var parts = new List<string>();

        var returnedBy =
            Clean(request.ReturnedBy);

        var reason =
            Clean(request.Reason);

        var remarks =
            Clean(request.Remarks);

        if (returnedBy is not null)
        {
            parts.Add(
                $"Returned By: {returnedBy}");
        }

        if (reason is not null)
        {
            parts.Add(
                $"Reason: {reason}");
        }

        if (remarks is not null)
        {
            parts.Add(remarks);
        }

        return parts.Count == 0
            ? null
            : string.Join(
                " | ",
                parts);
    }
}
