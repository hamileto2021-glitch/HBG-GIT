using CSM.Application.Common.Dtos;
using System.Data;
using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockIssues;
using CSM.Application.Inventory.StockIssues.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using CSM.Application.Notifications;

namespace CSM.Infrastructure.Services;

public sealed class StockIssueService : IStockIssueService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly ILowStockNotificationService _lowStockNotificationService;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public StockIssueService(
        ApplicationDbContext dbContext,
        ILowStockNotificationService lowStockNotificationService,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _lowStockNotificationService = lowStockNotificationService;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<StockIssueResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Where(x => x.MovementType == StockMovementType.Issue)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);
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
            .ToListAsync(cancellationToken);

        var issueIds = records.Select(x => x.Id).ToArray();
        if (issueIds.Length == 0)
            return [];

        var usageQuery = _dbContext.DailyMaterialUsages
            .AsNoTracking()
            .Where(x =>
                x.StockIssueMovementId.HasValue &&
                issueIds.Contains(x.StockIssueMovementId.Value) &&
                !x.IsDeleted);

        var directReturnQuery = _dbContext.StockMovements
            .AsNoTracking()
            .Where(x =>
                x.MovementType == StockMovementType.Return &&
                x.ReferenceType == "StockReturn" &&
                x.ReferenceId.HasValue &&
                issueIds.Contains(x.ReferenceId.Value));

        if (IsSuperAdmin(actor))
        {
            usageQuery = usageQuery.IgnoreQueryFilters();
            directReturnQuery = directReturnQuery.IgnoreQueryFilters();
        }
        else
        {
            var companyId = GetActorCompanyId(actor);
            usageQuery = usageQuery.Where(x => x.CompanyId == companyId);
            directReturnQuery = directReturnQuery.Where(x => x.CompanyId == companyId);
        }

        var usageTotals = await usageQuery
            .GroupBy(x => x.StockIssueMovementId!.Value)
            .Select(group => new
            {
                IssueId = group.Key,
                Allocated = group.Sum(x => x.QuantityIssued),
                Used = group.Sum(x => x.QuantityUsed),
                Returned = group.Sum(x => x.QuantityReturned)
            })
            .ToDictionaryAsync(x => x.IssueId, cancellationToken);

        var directReturnTotals = await directReturnQuery
            .GroupBy(x => x.ReferenceId!.Value)
            .Select(group => new
            {
                IssueId = group.Key,
                Returned = group.Sum(x => x.Quantity)
            })
            .ToDictionaryAsync(x => x.IssueId, cancellationToken);

        var responses = records.Select(Map).ToList();
        foreach (var response in responses)
        {
            usageTotals.TryGetValue(response.StockMovementId, out var usage);
            directReturnTotals.TryGetValue(response.StockMovementId, out var directReturns);

            response.RemainingDailyUsageAllocationQuantity = Math.Max(
                0m,
                response.QuantityIssued -
                (usage?.Allocated ?? 0m) -
                (directReturns?.Returned ?? 0m));

            response.RemainingReturnableQuantity = Math.Max(
                0m,
                response.QuantityIssued -
                (usage?.Used ?? 0m) -
                (usage?.Returned ?? 0m) -
                (directReturns?.Returned ?? 0m));
        }

        return responses;
    }

    public async Task<PagedResponse<StockIssueResponse>> GetPagedAsync(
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
            .Where(x => x.MovementType == StockMovementType.Issue)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);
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
            throw new StockIssueManagementException(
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
                throw new StockIssueManagementException(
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

        var issueIds = records.Select(x => x.Id).ToArray();

        var usageQuery = _dbContext.DailyMaterialUsages
            .AsNoTracking()
            .Where(x =>
                x.StockIssueMovementId.HasValue &&
                issueIds.Contains(x.StockIssueMovementId.Value) &&
                !x.IsDeleted);

        var directReturnQuery = _dbContext.StockMovements
            .AsNoTracking()
            .Where(x =>
                x.MovementType == StockMovementType.Return &&
                x.ReferenceType == "StockReturn" &&
                x.ReferenceId.HasValue &&
                issueIds.Contains(x.ReferenceId.Value));

        if (IsSuperAdmin(actor))
        {
            usageQuery = usageQuery.IgnoreQueryFilters();
            directReturnQuery = directReturnQuery.IgnoreQueryFilters();
        }
        else
        {
            var companyId = GetActorCompanyId(actor);
            usageQuery = usageQuery.Where(x => x.CompanyId == companyId);
            directReturnQuery = directReturnQuery.Where(x => x.CompanyId == companyId);
        }

        var usageTotals = await usageQuery
            .GroupBy(x => x.StockIssueMovementId!.Value)
            .Select(group => new
            {
                IssueId = group.Key,
                Allocated = group.Sum(x => x.QuantityIssued),
                Used = group.Sum(x => x.QuantityUsed),
                Returned = group.Sum(x => x.QuantityReturned)
            })
            .ToDictionaryAsync(x => x.IssueId, cancellationToken);

        var directReturnTotals = await directReturnQuery
            .GroupBy(x => x.ReferenceId!.Value)
            .Select(group => new
            {
                IssueId = group.Key,
                Returned = group.Sum(x => x.Quantity)
            })
            .ToDictionaryAsync(x => x.IssueId, cancellationToken);

        var responses = records.Select(Map).ToList();
        foreach (var response in responses)
        {
            usageTotals.TryGetValue(response.StockMovementId, out var usage);
            directReturnTotals.TryGetValue(response.StockMovementId, out var directReturns);

            response.RemainingDailyUsageAllocationQuantity = Math.Max(
                0m,
                response.QuantityIssued -
                (usage?.Allocated ?? 0m) -
                (directReturns?.Returned ?? 0m));

            response.RemainingReturnableQuantity = Math.Max(
                0m,
                response.QuantityIssued -
                (usage?.Used ?? 0m) -
                (usage?.Returned ?? 0m) -
                (directReturns?.Returned ?? 0m));
        }

        return new PagedResponse<StockIssueResponse>(
            responses,
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<StockIssueResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockMovementId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsureCanReadAsync(currentUserId, cancellationToken);

        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Where(x =>
                x.Id == stockMovementId &&
                x.MovementType == StockMovementType.Issue)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);

            query = query.Where(x => x.CompanyId == companyId);
        }

        var movement = await query.SingleOrDefaultAsync(cancellationToken)
            ?? throw new StockIssueManagementException("Stock issue was not found.", ManagementErrorType.NotFound);

        await EnsureSiteAccessAsync(
            actor,
            movement.StockItem.ConstructionSiteId,
            cancellationToken);

        return Map(movement);

    }

    public async Task<StockIssueResponse> CreateAsync(
        Guid currentUserId,
        CreateStockIssueRequest request,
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
                ?? throw new StockIssueManagementException(
                    "Construction site was not found.");

            companyId = site.CompanyId;

            if (!site.IsActive ||
                site.Status is SiteStatus.Completed or SiteStatus.Closed)
            {
                throw new StockIssueManagementException(
                    "The construction site is not operational.");
            }
        }
        else if (IsSuperAdmin(actor))
        {
            if (!request.CompanyId.HasValue ||
                request.CompanyId.Value == Guid.Empty)
            {
                throw new StockIssueManagementException(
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
            throw new StockIssueManagementException(
                "The selected company does not match the stock scope.");
        }

        EnsureCompanyAccess(actor, companyId);

        if (!await _dbContext.Companies.AnyAsync(
                x => x.Id == companyId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken))
        {
            throw new StockIssueManagementException(
                "The selected company is unavailable or inactive.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                siteId,
                cancellationToken))
        {
            throw new StockIssueManagementException(
                "The selected inventory scope is outside your authorization.");
        }

        var siteName = siteId.HasValue
            ? await _dbContext.ConstructionSites
                .Where(x => x.Id == siteId.Value &&
                            x.CompanyId == companyId)
                .Select(x => x.Name)
                .SingleAsync(cancellationToken)
            : "Company";

        var material = await _dbContext.Materials
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.Id == request.MaterialId &&
                    x.CompanyId == companyId,
                cancellationToken)
            ?? throw new StockIssueManagementException(
                "Material was not found for this company.");

        string generatedNumber = string.Empty;

        var strategy =
            _dbContext.Database.CreateExecutionStrategy();

        Guid stockMovementId = Guid.Empty;
        Guid issuedStockItemId = Guid.Empty;
        decimal quantityBefore = 0m;
        decimal quantityAfter = 0m;
        decimal unitCost = 0m;

        await strategy.ExecuteAsync(
            async () =>
            {
                await using var transaction =
                    await _dbContext.Database
                        .BeginTransactionAsync(
                                IsolationLevel.Serializable,
                                cancellationToken);

                try
                {
                    var stockItem =
                        await _dbContext.StockItems
                            .SingleOrDefaultAsync(
                                x =>
                                    x.CompanyId ==
                                        companyId &&
                                    x.ConstructionSiteId == siteId &&
                                    x.MaterialId ==
                                        material.Id,
                                cancellationToken)
                        ?? throw new StockIssueManagementException(
                            "Stock item was not found for the selected inventory scope and material.");

                    var availableQuantity =
                        stockItem.QuantityOnHand -
                        stockItem.QuantityReserved;

                    if (request.Quantity >
                        availableQuantity)
                    {
                        throw new StockIssueManagementException(
                            "Issue quantity exceeds the available stock quantity.");
                    }

                    var issueYear = request.IssueDateUtc.Year;
                    var numberPrefix = $"ISS-{issueYear}-";

                    var existingCodes = await _dbContext.StockMovements
                        .IgnoreQueryFilters()
                        .Where(x =>
                            x.CompanyId == companyId &&
                            x.MovementType == StockMovementType.Issue &&
                            x.ReferenceType == "StockIssue" &&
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
                        companyId,
                        "StockIssue",
                        "ISS",
                        issueYear,
                        existingMaximum,
                        cancellationToken);

                    quantityBefore =
                        stockItem.QuantityOnHand;

                    unitCost =
                        stockItem.AverageUnitCost;

                    stockItem.QuantityOnHand -=
                        request.Quantity;

                    quantityAfter =
                        stockItem.QuantityOnHand;

                    var movement = new StockMovement
                    {
                        CompanyId = stockItem.CompanyId,
                        StockItemId = stockItem.Id,

                        MovementType = StockMovementType.Issue,
                        MovementDateUtc = request.IssueDateUtc,

                        Quantity = request.Quantity,

                        // Save audit balances
                        StockBalanceBefore = quantityBefore,
                        StockBalanceAfter = quantityAfter,

                        UnitCost = unitCost,

                        ReferenceType = "StockIssue",
                        ReferenceNumber = generatedNumber,

                        Remarks = BuildRemarks(request)
                    };

                    _dbContext.StockMovements.Add(movement);

                    await _dbContext.SaveChangesAsync(cancellationToken);

                    await _lowStockNotificationService.NotifyIfLowStockAsync(
                        stockItem.Id,
                        currentUserId,
                        cancellationToken);

                    stockMovementId = movement.Id;
                    issuedStockItemId = stockItem.Id;

                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    await transaction.RollbackAsync(
                        cancellationToken);

                    throw;
                }
            });

        return new StockIssueResponse
        {
            StockMovementId =
                stockMovementId,

            StockItemId = issuedStockItemId,

            CompanyId = companyId,

            ConstructionSiteId = siteId,

            SiteName = siteName,

            MaterialId =
                material.Id,

            MaterialCode =
                material.MaterialCode,

            MaterialName =
                material.Name,

            UnitOfMeasure =
                material.UnitOfMeasure,

            QuantityIssued =
                request.Quantity,

            QuantityOnHandBefore =
                quantityBefore,

            QuantityOnHandAfter =
                quantityAfter,

            UnitCost =
                unitCost,

            TotalCost =
                request.Quantity * unitCost,

            IssueDateUtc =
                request.IssueDateUtc,

            ReferenceNumber = generatedNumber,

            IssuedTo =
                Clean(request.IssuedTo),

            Purpose =
                Clean(request.Purpose),

            Remarks =
                Clean(request.Remarks)
        };
    }

    private static StockIssueResponse Map(StockMovement movement)
    {
        var remarks = movement.Remarks ?? string.Empty;

        string? issuedTo = null;
        string? purpose = null;
        string? note = null;

        foreach (var part in remarks.Split(" | ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("Issued To: "))
            {
                issuedTo = part["Issued To: ".Length..];
            }
            else if (part.StartsWith("Purpose: "))
            {
                purpose = part["Purpose: ".Length..];
            }
            else
            {
                note = part;
            }
        }

        return new StockIssueResponse
        {
            StockMovementId = movement.Id,
            StockItemId = movement.StockItemId,
            CompanyId = movement.CompanyId,
            ConstructionSiteId = movement.StockItem.ConstructionSiteId,
            SiteName = movement.StockItem.ConstructionSite?.Name ?? "Company",
            MaterialId = movement.StockItem.MaterialId,
            MaterialCode = movement.StockItem.Material.MaterialCode,
            MaterialName = movement.StockItem.Material.Name,
            UnitOfMeasure = movement.StockItem.Material.UnitOfMeasure,
            QuantityIssued = movement.Quantity,
            QuantityOnHandBefore = movement.StockBalanceBefore ?? 0m,
            QuantityOnHandAfter  = movement.StockBalanceAfter ?? 0m,
            UnitCost = movement.UnitCost ?? 0m,
            TotalCost = movement.Quantity * (movement.UnitCost ?? 0m),
            IssueDateUtc = movement.MovementDateUtc,
            ReferenceNumber = movement.ReferenceNumber ?? string.Empty,
            IssuedTo = issuedTo,
            Purpose = purpose,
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
            ?? throw new StockIssueManagementException(
                "Current user was not found.");
    }

    private static void ValidateRequest(
        CreateStockIssueRequest request)
    {
        if (request.ConstructionSiteId == Guid.Empty ||
            request.CompanyScope == request.ConstructionSiteId.HasValue)
        {
            throw new StockIssueManagementException(
                "Select either company inventory or a valid construction site.");
        }

        if (request.MaterialId ==
            Guid.Empty)
        {
            throw new StockIssueManagementException(
                "Material is required.");
        }

        if (request.Quantity <= 0m)
        {
            throw new StockIssueManagementException(
                "Issue quantity must be greater than zero.");
        }

        if (request.IssueDateUtc ==
            default)
        {
            throw new StockIssueManagementException(
                "Issue date is required.");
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

        throw new StockIssueManagementException(
            "You are not authorized to view stock issues.");
    }

    private async Task EnsureCanAdjustAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        if (await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Procurement_Inventory_Adjust.ToString(),
                cancellationToken))
        {
            return;
        }

        throw new StockIssueManagementException(
            "You are not authorized to manage stock issues.");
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
            throw new StockIssueManagementException(
                "You are not authorized to access this company stock.");
        }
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
            throw new StockIssueManagementException(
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
                throw new StockIssueManagementException(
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
            throw new StockIssueManagementException(
                "You are not authorized to access this construction site.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                site.CompanyId,
                site.Id,
                cancellationToken))
        {
            throw new StockIssueManagementException(
                "You are not assigned to this construction site.");
        }
    }

    private static Guid GetActorCompanyId(
        User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new StockIssueManagementException(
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

    private static string? Clean(
        string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static string? BuildRemarks(
        CreateStockIssueRequest request)
    {
        var parts = new List<string>();

        var issuedTo =
            Clean(request.IssuedTo);

        var purpose =
            Clean(request.Purpose);

        var remarks =
            Clean(request.Remarks);

        if (issuedTo is not null)
        {
            parts.Add(
                $"Issued To: {issuedTo}");
        }

        if (purpose is not null)
        {
            parts.Add(
                $"Purpose: {purpose}");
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
