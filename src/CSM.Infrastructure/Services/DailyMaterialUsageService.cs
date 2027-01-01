using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.DailyMaterialUsage;
using CSM.Application.Inventory.DailyMaterialUsage.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Entities.Projects;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using CSM.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class DailyMaterialUsageService :
    IDailyMaterialUsageService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public DailyMaterialUsageService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<DailyMaterialUsageResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var query = _dbContext.DailyMaterialUsages
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .Include(x => x.Material)
            .Include(x => x.DailyProgressLog)
            .Include(x => x.LoggedByUser)
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }
        else
        {
            var companyId = actor.CompanyId
                ?? throw new DailyMaterialUsageManagementException(
                    "Authenticated user has no company assignment.", ManagementErrorType.Forbidden);
            query = query.Where(x => x.CompanyId == companyId);

            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(x =>
                    assignedSiteIds.Contains(x.ConstructionSiteId));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                query = query.Where(_ => false);
            }
        }

        query = query.Where(x => !x.IsDeleted);

        var records = await query
            .OrderByDescending(x => x.Date)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return records
            .Select(Map)
            .ToArray();
    }

    public async Task<DailyMaterialUsageResponse> CreateAsync(
        Guid currentUserId,
        CreateDailyMaterialUsageRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsureCanAdjustAsync(currentUserId, cancellationToken);

        ValidateRequest(request);

        var siteQuery = _dbContext.ConstructionSites
            .AsNoTracking()
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            siteQuery = siteQuery.IgnoreQueryFilters();
        }

        var site = await siteQuery
            .SingleOrDefaultAsync(
                x =>
                    x.Id == request.ConstructionSiteId &&
                    x.IsActive &&
                    !x.IsDeleted &&
                    x.Status != SiteStatus.Completed &&
                    x.Status != SiteStatus.Closed,
                cancellationToken)
            ?? throw new DailyMaterialUsageManagementException(
                "Construction site was not found or is inactive.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(
            actor,
            site.CompanyId);

        var materialQuery = _dbContext.Materials
            .AsNoTracking()
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            materialQuery = materialQuery.IgnoreQueryFilters();
        }

        var material = await materialQuery
            .SingleOrDefaultAsync(
                x =>
                    x.Id == request.MaterialId &&
                    x.CompanyId == site.CompanyId &&
                    x.IsActive &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyMaterialUsageManagementException(
                "Material was not found or is inactive for this company.", ManagementErrorType.NotFound);

        DailyProgressLog? progressLog = null;

        if (request.DailyProgressLogId.HasValue)
        {
            var progressLogQuery = _dbContext.DailyProgressLogs
                .AsQueryable();

            if (IsSuperAdmin(actor))
            {
                progressLogQuery = progressLogQuery.IgnoreQueryFilters();
            }

            progressLog = await progressLogQuery
                .Include(x => x.Project)
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == request.DailyProgressLogId.Value &&
                        x.CompanyId == site.CompanyId &&
                        !x.IsDeleted,
                    cancellationToken)
                ?? throw new DailyMaterialUsageManagementException(
                    "Daily progress log was not found for this company.", ManagementErrorType.NotFound);

            if (progressLog.Project.ConstructionSiteId != site.Id)
            {
                throw new DailyMaterialUsageManagementException(
                    "Daily progress log does not belong to the selected construction site.");
            }

            if (progressLog.CompanyId != site.CompanyId)
            {
                throw new DailyMaterialUsageManagementException(
                    "Daily progress log does not belong to this company.");
            }

            if (request.Date != progressLog.LogDate)
            {
                throw new DailyMaterialUsageManagementException(
                    "Usage date must match the daily progress log date.");
            }
        }

        var strategy =
            _dbContext.Database.CreateExecutionStrategy();

        Guid usageId = Guid.Empty;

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
                    var stockItemQuery = _dbContext.StockItems
                        .AsQueryable();

                    if (IsSuperAdmin(actor))
                    {
                        stockItemQuery = stockItemQuery.IgnoreQueryFilters();
                    }

                    var stockItem =
                        await stockItemQuery
                            .SingleOrDefaultAsync(
                                x =>
                                    x.CompanyId == site.CompanyId &&
                                    x.ConstructionSiteId == site.Id &&
                                    x.MaterialId == material.Id &&
                                    !x.IsDeleted,
                                cancellationToken)
                        ?? throw new DailyMaterialUsageManagementException(
                            "Stock item was not found for the selected site and material.", ManagementErrorType.NotFound);


                    if (!request.StockIssueMovementId.HasValue ||
                        request.StockIssueMovementId.Value == Guid.Empty)
                    {
                        throw new DailyMaterialUsageManagementException(
                            "Original stock issue is required.");
                    }

                    var issueQuery = _dbContext.StockMovements.AsQueryable();

                    if (IsSuperAdmin(actor))
                        issueQuery = issueQuery.IgnoreQueryFilters();

                    var originalIssue = await issueQuery.SingleOrDefaultAsync(
                        x => x.Id == request.StockIssueMovementId.Value &&
                             x.CompanyId == site.CompanyId &&
                             x.StockItemId == stockItem.Id &&
                             !x.IsDeleted &&
                             x.MovementType == Domain.Enums.StockMovementType.Issue &&
                             x.ReferenceType == "StockIssue",
                        cancellationToken)
                        ?? throw new DailyMaterialUsageManagementException(
                            "Original stock issue was not found for the selected site and material.", ManagementErrorType.NotFound);

                    if (!await UserSiteScope.HasAccessToSiteAsync(
                            _dbContext, actor, site.CompanyId, site.Id, cancellationToken))
                    {
                        throw new DailyMaterialUsageManagementException(
                            "You are not assigned to this construction site's stock scope.", ManagementErrorType.Forbidden);
                    }

                    var allocationsQuery = _dbContext.DailyMaterialUsages.AsQueryable();
                    var directReturnsQuery = _dbContext.StockMovements.AsQueryable();

                    if (IsSuperAdmin(actor))
                    {
                        allocationsQuery = allocationsQuery.IgnoreQueryFilters();
                        directReturnsQuery = directReturnsQuery.IgnoreQueryFilters();
                    }

                    var previouslyAllocated = await allocationsQuery
                        .Where(x => x.CompanyId == site.CompanyId &&
                                    x.StockIssueMovementId == originalIssue.Id &&
                                    !x.IsDeleted)
                        .SumAsync(x => (decimal?)x.QuantityIssued, cancellationToken) ?? 0m;

                    var previouslyReturnedDirectly = await directReturnsQuery
                        .Where(x => x.CompanyId == site.CompanyId &&
                                    x.MovementType == Domain.Enums.StockMovementType.Return &&
                                    x.ReferenceType == "StockReturn" &&
                                    x.ReferenceId == originalIssue.Id)
                        .SumAsync(x => (decimal?)x.Quantity, cancellationToken) ?? 0m;

                    var availableAllocation = originalIssue.Quantity -
                                              previouslyAllocated -
                                              previouslyReturnedDirectly;

                    if (request.QuantityIssued > availableAllocation)
                    {
                        throw new DailyMaterialUsageManagementException(
                            $"Issued quantity exceeds the remaining allocation of {Math.Max(0m, availableAllocation)}.", ManagementErrorType.Conflict);
                    }

                    var returnQuantityBefore =
                        stockItem.QuantityOnHand;

                    var returnUnitCost =
                        originalIssue.UnitCost ??
                        stockItem.AverageUnitCost;

                    if (request.QuantityReturned > 0m)
                    {
                        var existingInventoryValue =
                            returnQuantityBefore *
                            stockItem.AverageUnitCost;

                        var returnedInventoryValue =
                            request.QuantityReturned *
                            returnUnitCost;

                        stockItem.QuantityOnHand +=
                            request.QuantityReturned;

                        stockItem.AverageUnitCost =
                            (existingInventoryValue + returnedInventoryValue) /
                            stockItem.QuantityOnHand;
                    }

                    var returnQuantityAfter =
                        stockItem.QuantityOnHand;

                    if (stockItem.QuantityOnHand < 0m)
                    {
                        throw new DailyMaterialUsageManagementException(
                            "Daily material usage would result in negative stock.", ManagementErrorType.Conflict);
                    }

                    var quantityVariance =
                        request.QuantityIssued -
                        request.QuantityUsed -
                        request.QuantityReturned;

                    var requiresSupervisorReview =
                        quantityVariance != 0m;

                    var usageNumber =
                        await GetNextUsageNumberAsync(
                            site.CompanyId,
                            cancellationToken);

                    var usage =
                        new DailyMaterialUsage
                        {
                            CompanyId =
                                site.CompanyId,

                            UsageNumber =
                                usageNumber,

                            ConstructionSiteId =
                                site.Id,

                            MaterialId =
                                material.Id,

                            StockIssueMovementId =
                                originalIssue.Id,

                            DailyProgressLogId =
                                progressLog?.Id,

                            LoggedByUserId =
                                currentUserId,

                            Date =
                                request.Date,

                            QuantityIssued =
                                request.QuantityIssued,

                            QuantityUsed =
                                request.QuantityUsed,

                            QuantityReturned =
                                request.QuantityReturned,

                            QuantityVariance =
                                quantityVariance,

                            RequiresSupervisorReview =
                                requiresSupervisorReview,

                            Unit =
                                request.Unit.Trim(),

                            Notes =
                                Clean(request.Notes)
                        };

                    _dbContext.DailyMaterialUsages.Add(
                        usage);

                    if (request.QuantityReturned > 0m)
                    {
                        _dbContext.StockMovements.Add(
                            new StockMovement
                            {
                                CompanyId =
                                    site.CompanyId,

                                StockItemId =
                                    stockItem.Id,

                                MovementType =
                                    Domain.Enums.StockMovementType.Return,

                                MovementDateUtc =
                                    DateTime.UtcNow,

                                Quantity =
                                    request.QuantityReturned,

                                StockBalanceBefore =
                                    returnQuantityBefore,

                                StockBalanceAfter =
                                    returnQuantityAfter,

                                UnitCost =
                                    returnUnitCost,

                                ReferenceType =
                                    "DailyMaterialUsage",

                                ReferenceId =
                                    usage.Id,

                                ReferenceNumber =
                                    usage.Id.ToString(),

                                Remarks =
                                    $"Daily material return. " +
                                    $"Returned: {request.QuantityReturned} " +
                                    $"{request.Unit}."
                            });
                    }

                    await _dbContext.SaveChangesAsync(
                        cancellationToken);

                    usageId =
                        usage.Id;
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

        var savedUsageQuery = _dbContext.DailyMaterialUsages
            .AsNoTracking()
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            savedUsageQuery = savedUsageQuery.IgnoreQueryFilters();
        }

        var savedUsage =
            await savedUsageQuery
                .Include(x => x.ConstructionSite)
                .Include(x => x.Material)
                .Include(x => x.LoggedByUser)
                .SingleAsync(
                    x =>
                        x.Id == usageId &&
                        !x.IsDeleted,
                    cancellationToken);

        var quantityVariance =
            savedUsage.QuantityIssued -
            savedUsage.QuantityUsed -
            savedUsage.QuantityReturned;

        return new DailyMaterialUsageResponse
        {
            Id =
                savedUsage.Id,

            UsageNumber =
                savedUsage.UsageNumber,

            ConstructionSiteId =
                savedUsage.ConstructionSiteId,

            ConstructionSiteName =
                savedUsage.ConstructionSite.Name,

            MaterialId =
                savedUsage.MaterialId,

            MaterialCode =
                savedUsage.Material.MaterialCode,

            MaterialName =
                savedUsage.Material.Name,

            DailyProgressLogId =
                savedUsage.DailyProgressLogId,

            LoggedByUserId =
                savedUsage.LoggedByUserId,

            LoggedByUserName =
                $"{savedUsage.LoggedByUser.FirstName} " +
                $"{savedUsage.LoggedByUser.LastName}".Trim(),

            Date =
                savedUsage.Date,

            QuantityIssued =
                savedUsage.QuantityIssued,

            QuantityUsed =
                savedUsage.QuantityUsed,

            QuantityReturned =
                savedUsage.QuantityReturned,

            QuantityVariance =
                savedUsage.QuantityVariance,

            RequiresSupervisorReview =
                savedUsage.RequiresSupervisorReview,
            Unit =
                savedUsage.Unit,

            Notes =
                savedUsage.Notes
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
                x =>
                    x.Id == currentUserId &&
                    x.IsActive &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyMaterialUsageManagementException(
                "Current user was not found or is inactive.", ManagementErrorType.NotFound);
    }

    private async Task<string> GetNextUsageNumberAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var lastUsageNumber =
            await _dbContext.DailyMaterialUsages
                .IgnoreQueryFilters()
                .Where(x =>
                    x.CompanyId == companyId &&
                    !x.IsDeleted)
                .OrderByDescending(x => x.UsageNumber)
                .Select(x => x.UsageNumber)
                .FirstOrDefaultAsync(
                    cancellationToken);

        var nextNumber = 1;

        if (!string.IsNullOrWhiteSpace(lastUsageNumber) &&
            lastUsageNumber.StartsWith(
                "DMU-",
                StringComparison.OrdinalIgnoreCase))
        {
            var numericPart =
                lastUsageNumber.Substring(4);

            if (int.TryParse(
                    numericPart,
                    out var currentNumber))
            {
                nextNumber = currentNumber + 1;
            }
        }

        return $"DMU-{nextNumber:D6}";
    }

    private static DailyMaterialUsageResponse Map(
        DailyMaterialUsage usage)
    {
        return new DailyMaterialUsageResponse
        {
            Id = usage.Id,

            ConstructionSiteId = usage.ConstructionSiteId,
            ConstructionSiteName = usage.ConstructionSite.Name,

            MaterialId = usage.MaterialId,
            MaterialCode = usage.Material.MaterialCode,
            MaterialName = usage.Material.Name,

            DailyProgressLogId = usage.DailyProgressLogId,

            LoggedByUserId = usage.LoggedByUserId,
            LoggedByUserName =
                $"{usage.LoggedByUser.FirstName} {usage.LoggedByUser.LastName}".Trim(),

            Date = usage.Date,

            QuantityIssued = usage.QuantityIssued,
            QuantityUsed = usage.QuantityUsed,
            QuantityReturned = usage.QuantityReturned,
            QuantityVariance = usage.QuantityVariance,

            RequiresSupervisorReview = usage.RequiresSupervisorReview,

            Unit = usage.Unit,
            Notes = usage.Notes
        };
    }

    private static void ValidateRequest(
        CreateDailyMaterialUsageRequest request)
    {
        if (request.ConstructionSiteId ==
            Guid.Empty)
        {
            throw new DailyMaterialUsageManagementException(
                "Construction site is required.");
        }

        if (request.MaterialId ==
            Guid.Empty)
        {
            throw new DailyMaterialUsageManagementException(
                "Material is required.");
        }

        if (!request.StockIssueMovementId.HasValue ||
            request.StockIssueMovementId.Value == Guid.Empty)
        {
            throw new DailyMaterialUsageManagementException(
                "Original stock issue is required.");
        }

        if (request.DailyProgressLogId ==
            Guid.Empty)
        {
            throw new DailyMaterialUsageManagementException(
                "Daily progress log is required.");
        }

        if (request.Date == default)
        {
            throw new DailyMaterialUsageManagementException(
                "Usage date is required.");
        }

        if (request.QuantityIssued <= 0m)
        {
            throw new DailyMaterialUsageManagementException(
                "Issued quantity must be greater than zero.");
        }

        if (request.QuantityUsed < 0m)
        {
            throw new DailyMaterialUsageManagementException(
                "Used quantity cannot be negative.");
        }

        if (request.QuantityReturned < 0m)
        {
            throw new DailyMaterialUsageManagementException(
                "Returned quantity cannot be negative.");
        }

        if (request.QuantityUsed >
            request.QuantityIssued)
        {
            throw new DailyMaterialUsageManagementException(
                "Used quantity cannot exceed issued quantity.");
        }

        var maximumReturnable =
            request.QuantityIssued -
            request.QuantityUsed;

        if (request.QuantityReturned >
            maximumReturnable)
        {
            throw new DailyMaterialUsageManagementException(
                "Returned quantity cannot exceed issued quantity minus used quantity.");
        }

        if (string.IsNullOrWhiteSpace(
                request.Unit))
        {
            throw new DailyMaterialUsageManagementException(
                "Unit is required.");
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

        throw new DailyMaterialUsageManagementException(
            "You are not authorized to view daily material usage.",
            ManagementErrorType.Forbidden);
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

        throw new DailyMaterialUsageManagementException(
            "You are not authorized to manage daily material usage.",
            ManagementErrorType.Forbidden);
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
            throw new DailyMaterialUsageManagementException(
                "You are not authorized to access this company stock.", ManagementErrorType.Forbidden);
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
}
