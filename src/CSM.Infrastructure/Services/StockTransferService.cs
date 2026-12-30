using System.Data;
using CSM.Application.Common.Dtos;
using CSM.Application.Common.Exceptions;
using CSM.Application.Inventory.StockTransfers;
using CSM.Application.Inventory.StockTransfers.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Procurement;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using CSM.Domain.Enums;

namespace CSM.Infrastructure.Services;

public sealed partial class StockTransferService
    : IStockTransferService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly DocumentNumberGenerator _numberGenerator;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public StockTransferService(
        ApplicationDbContext dbContext,
        DocumentNumberGenerator numberGenerator,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _numberGenerator = numberGenerator;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<List<StockTransferResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanReadAsync(currentUserId, cancellationToken);

        IQueryable<StockMovement> query = _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Where(x =>
                x.ReferenceType == "StockTransfer" &&
                x.MovementType == StockMovementType.TransferOut);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(x => x.CompanyId == companyId);
        }

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(movement =>
                    assignedSiteIds.Contains(
                        movement.StockItem.ConstructionSiteId) ||
                    _dbContext.StockMovements.Any(destination =>
                        destination.ReferenceType == "StockTransfer" &&
                        destination.ReferenceNumber == movement.ReferenceNumber &&
                        destination.MovementType == StockMovementType.TransferIn &&
                        destination.CompanyId == movement.CompanyId &&
                        assignedSiteIds.Contains(
                            destination.StockItem.ConstructionSiteId)));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        var transfers = await query
            .OrderByDescending(x => x.MovementDateUtc)
            .ToListAsync(cancellationToken);

        var results = new List<StockTransferResponse>();

        foreach (var movement in transfers)
        {
            var destination = await _dbContext.StockMovements
                .AsNoTracking()
                .Include(x => x.StockItem)
                    .ThenInclude(x => x.ConstructionSite)
                .FirstOrDefaultAsync(x =>
                    x.ReferenceType == "StockTransfer" &&
                    x.ReferenceNumber == movement.ReferenceNumber &&
                    x.CompanyId == movement.CompanyId &&
                    x.MovementType == StockMovementType.TransferIn,
                    cancellationToken);

            results.Add(new StockTransferResponse
            {
                TransferOutMovementId = movement.Id,
                TransferInMovementId = destination?.Id ?? Guid.Empty,

                MaterialId = movement.StockItem.MaterialId,
                MaterialCode = movement.StockItem.Material.MaterialCode,
                MaterialName = movement.StockItem.Material.Name,
                UnitOfMeasure = movement.StockItem.Material.UnitOfMeasure,

                SourceConstructionSiteId = movement.StockItem.ConstructionSiteId,
                SourceSiteName = movement.StockItem.ConstructionSite.Name,

                DestinationConstructionSiteId = destination?.StockItem.ConstructionSiteId ?? Guid.Empty,
                DestinationSiteName = destination?.StockItem.ConstructionSite.Name ?? "",

                FromSiteId = movement.StockItem.ConstructionSiteId,
                ToSiteId = destination?.StockItem.ConstructionSiteId ?? Guid.Empty,

                FromSiteName = movement.StockItem.ConstructionSite.Name,
                ToSiteName = destination?.StockItem.ConstructionSite.Name ?? "",

                Quantity = movement.Quantity,
                UnitCost = movement.UnitCost ?? 0m,

                SourceQuantityBefore = 0,
                SourceQuantityAfter = 0,
                DestinationQuantityBefore = 0,
                DestinationQuantityAfter = 0,

                TransferDateUtc = movement.MovementDateUtc,
                TransferNumber = movement.ReferenceNumber ?? "",

                Remarks = movement.Remarks
            });
        }

        return results;
    }

    public async Task<PagedResponse<StockTransferResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanReadAsync(currentUserId, cancellationToken);

        IQueryable<StockMovement> query = _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.Material)
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Where(x =>
                x.ReferenceType == "StockTransfer" &&
                x.MovementType == StockMovementType.TransferOut);

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(x => x.CompanyId == companyId);
        }

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(movement =>
                    assignedSiteIds.Contains(
                        movement.StockItem.ConstructionSiteId) ||
                    _dbContext.StockMovements.Any(destination =>
                        destination.ReferenceType == "StockTransfer" &&
                        destination.ReferenceNumber == movement.ReferenceNumber &&
                        destination.MovementType == StockMovementType.TransferIn &&
                        destination.CompanyId == movement.CompanyId &&
                        assignedSiteIds.Contains(
                            destination.StockItem.ConstructionSiteId)));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        if (constructionSiteId.HasValue)
        {
            var requestedSiteId = constructionSiteId.Value;
            query = query.Where(movement =>
                movement.StockItem.ConstructionSiteId == requestedSiteId ||
                _dbContext.StockMovements.Any(destination =>
                    destination.ReferenceType == "StockTransfer" &&
                    destination.ReferenceNumber == movement.ReferenceNumber &&
                    destination.MovementType == StockMovementType.TransferIn &&
                    destination.CompanyId == movement.CompanyId &&
                    destination.StockItem.ConstructionSiteId == requestedSiteId));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        var skip = (int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue);

        var transfers = await query
            .OrderByDescending(x => x.MovementDateUtc)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var referenceNumbers = transfers
            .Select(x => x.ReferenceNumber)
            .Distinct()
            .ToArray();

        var companyIds = transfers
            .Select(x => x.CompanyId)
            .Distinct()
            .ToArray();

        var destinations = await _dbContext.StockMovements
            .AsNoTracking()
            .Include(x => x.StockItem)
                .ThenInclude(x => x.ConstructionSite)
            .Where(x =>
                x.ReferenceType == "StockTransfer" &&
                x.MovementType == StockMovementType.TransferIn &&
                companyIds.Contains(x.CompanyId) &&
                referenceNumbers.Contains(x.ReferenceNumber))
            .ToListAsync(cancellationToken);

        var destinationLookup = destinations
            .GroupBy(x => (x.CompanyId, x.ReferenceNumber))
            .ToDictionary(group => group.Key, group => group.First());

        var results = new List<StockTransferResponse>();

        foreach (var movement in transfers)
        {
            destinationLookup.TryGetValue(
                (movement.CompanyId, movement.ReferenceNumber),
                out var destination);

            results.Add(new StockTransferResponse
            {
                TransferOutMovementId = movement.Id,
                TransferInMovementId = destination?.Id ?? Guid.Empty,

                MaterialId = movement.StockItem.MaterialId,
                MaterialCode = movement.StockItem.Material.MaterialCode,
                MaterialName = movement.StockItem.Material.Name,
                UnitOfMeasure = movement.StockItem.Material.UnitOfMeasure,

                SourceConstructionSiteId = movement.StockItem.ConstructionSiteId,
                SourceSiteName = movement.StockItem.ConstructionSite.Name,

                DestinationConstructionSiteId = destination?.StockItem.ConstructionSiteId ?? Guid.Empty,
                DestinationSiteName = destination?.StockItem.ConstructionSite.Name ?? "",

                FromSiteId = movement.StockItem.ConstructionSiteId,
                ToSiteId = destination?.StockItem.ConstructionSiteId ?? Guid.Empty,

                FromSiteName = movement.StockItem.ConstructionSite.Name,
                ToSiteName = destination?.StockItem.ConstructionSite.Name ?? "",

                Quantity = movement.Quantity,
                UnitCost = movement.UnitCost ?? 0m,

                SourceQuantityBefore = 0,
                SourceQuantityAfter = 0,
                DestinationQuantityBefore = 0,
                DestinationQuantityAfter = 0,

                TransferDateUtc = movement.MovementDateUtc,
                TransferNumber = movement.ReferenceNumber ?? "",

                Remarks = movement.Remarks
            });
        }

        return new PagedResponse<StockTransferResponse>(
            results,
            pageNumber,
            pageSize,
            totalCount,
            totalPages,
            pageNumber > 1,
            pageNumber < totalPages);
    }

    public async Task<StockTransferResponse> CreateAsync(
        Guid currentUserId,
        CreateStockTransferRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsureCanAdjustAsync(currentUserId, cancellationToken);

        ValidateRequest(request);

        string normalizedTransferNumber = string.Empty;

        var strategy =
            _dbContext.Database
                .CreateExecutionStrategy();

        Guid transferOutMovementId = Guid.Empty;
        Guid transferInMovementId = Guid.Empty;

        decimal sourceQuantityBefore = 0m;
        decimal sourceQuantityAfter = 0m;

        decimal destinationQuantityBefore = 0m;
        decimal destinationQuantityAfter = 0m;

        decimal unitCost = 0m;

        string sourceSiteName = string.Empty;
        string destinationSiteName = string.Empty;

        string materialCode = string.Empty;
        string materialName = string.Empty;
        string unitOfMeasure = string.Empty;

        Guid materialId = Guid.Empty;
        Guid companyId;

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
                    var sourceStock =
                        await _dbContext.StockItems
                            .Include(x => x.ConstructionSite)
                            .Include(x => x.Material)
                            .SingleOrDefaultAsync(
                                x =>
                                    x.ConstructionSiteId ==
                                        request.SourceConstructionSiteId &&
                                    x.MaterialId ==
                                        request.MaterialId,
                                cancellationToken)
                        ?? throw new StockTransferManagementException(
                            "Source stock item was not found.");

                    companyId = IsSuperAdmin(actor)
                        ? sourceStock.CompanyId
                        : GetActorCompanyId(actor);

                    EnsureCompanyAccess(actor, sourceStock.CompanyId);

                    var transferDateUtc = DateTime.SpecifyKind(
                        request.TransferDateUtc,
                        DateTimeKind.Utc);
                    var transferYear = transferDateUtc.Year;
                    var numberPrefix = $"TRF-{transferYear}-";

                    var existingCodes = await _dbContext.StockMovements
                        .IgnoreQueryFilters()
                        .Where(x =>
                            x.CompanyId == companyId &&
                            x.ReferenceType == "StockTransfer" &&
                            x.MovementType == StockMovementType.TransferOut &&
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

                    normalizedTransferNumber = await _numberGenerator.NextAsync(
                        companyId,
                        "StockTransfer",
                        "TRF",
                        transferYear,
                        existingMaximum,
                        cancellationToken);

                    if (!sourceStock.ConstructionSite.IsActive ||
                        sourceStock.ConstructionSite.Status is
                            SiteStatus.Completed or SiteStatus.Closed)
                    {
                        throw new StockTransferManagementException(
                            "Stock transfers cannot originate from inactive, completed or closed sites.");
                    }

                    var destinationSiteExists =
                        await _dbContext.ConstructionSites.AnyAsync(
                            x =>
                                x.Id == request.DestinationConstructionSiteId &&
                                x.CompanyId == companyId &&
                                x.IsActive &&
                                !x.IsDeleted &&
                                x.Status != SiteStatus.Completed &&
                                x.Status != SiteStatus.Closed,
                            cancellationToken);

                    if (!destinationSiteExists)
                    {
                        throw new StockTransferManagementException(
                            "The destination site must be active and belong to the same company.");
                    }

                    if (!IsSuperAdmin(actor))
                    {
                        var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                            _dbContext,
                            actor,
                            companyId,
                            cancellationToken);

                        if (HasRole(actor, AppRoles.SiteManager))
                        {
                            if (assignedSiteIds.Count > 0 &&
                                (!actor.DefaultSiteId.HasValue ||
                                 !assignedSiteIds.Contains(actor.DefaultSiteId.Value) ||
                                 request.SourceConstructionSiteId != actor.DefaultSiteId.Value ||
                                 !assignedSiteIds.Contains(request.DestinationConstructionSiteId)))
                            {
                                throw new StockTransferManagementException(
                                    "SiteManagers with site assignments can transfer stock only from their default site to another assigned site.");
                            }
                        }
                        else if ((assignedSiteIds.Count == 0 &&
                                  !UserSiteScope.HasCompanyWideSiteAccess(actor)) ||
                                 (assignedSiteIds.Count > 0 &&
                                  (!assignedSiteIds.Contains(request.SourceConstructionSiteId) ||
                                   !assignedSiteIds.Contains(request.DestinationConstructionSiteId))))
                        {
                            throw new StockTransferManagementException(
                                "Both transfer sites must be within your assigned site scope.");
                        }
                    }

                    var available =
                        sourceStock.QuantityOnHand -
                        sourceStock.QuantityReserved;

                    if (request.Quantity > available)
                    {
                        throw new StockTransferManagementException(
                            "Insufficient available stock.");
                    }
                    var destinationStock =
                        await _dbContext.StockItems
                            .Include(x => x.ConstructionSite)
                            .Include(x => x.Material)
                            .SingleOrDefaultAsync(
                                x =>
                                    x.ConstructionSiteId ==
                                        request.DestinationConstructionSiteId &&
                                    x.MaterialId ==
                                        request.MaterialId,
                                cancellationToken);

                                if (destinationStock is not null &&
                                    destinationStock.CompanyId != companyId)
                                {
                                    throw new StockTransferManagementException(
                                        "Destination stock belongs to a different company.");
                                }

                                if (destinationStock is null)
                                {
                                    destinationStock =
                                        new StockItem
                                        {
                                            CompanyId =
                                                sourceStock.CompanyId,

                                            ConstructionSiteId =
                                                request.DestinationConstructionSiteId,

                                            MaterialId =
                                                sourceStock.MaterialId,

                                            QuantityOnHand = 0m,

                                            QuantityReserved = 0m,

                                            AverageUnitCost =
                                                sourceStock.AverageUnitCost,

                                            ReorderLevel =
                                                sourceStock.ReorderLevel,

                                            MaximumStockLevel =
                                                sourceStock.MaximumStockLevel,

                                            StorageLocation =
                                                sourceStock.StorageLocation
                                        };

                                    _dbContext.StockItems.Add(
                                        destinationStock);

                                    await _dbContext.SaveChangesAsync(
                                        cancellationToken);

                                    destinationStock =
                                        await _dbContext.StockItems
                                            .Include(x => x.ConstructionSite)
                                            .Include(x => x.Material)
                                            .SingleAsync(
                                                x => x.Id == destinationStock.Id,
                                                cancellationToken);
                                }
                                sourceQuantityBefore =
                                    sourceStock.QuantityOnHand;

                                destinationQuantityBefore =
                                    destinationStock.QuantityOnHand;
                                    sourceStock.QuantityOnHand -=
                                        request.Quantity;

                                    destinationStock.QuantityOnHand +=
                                        request.Quantity;

                                    sourceQuantityAfter =
                                        sourceStock.QuantityOnHand;

                                    destinationQuantityAfter =
                                        destinationStock.QuantityOnHand;

                                    unitCost =
                                        sourceStock.AverageUnitCost;

                                    sourceSiteName =
                                        sourceStock.ConstructionSite.Name;

                                    destinationSiteName =
                                        destinationStock.ConstructionSite.Name;

                                    materialId =
                                        sourceStock.MaterialId;

                                    materialCode =
                                        sourceStock.Material.MaterialCode;

                                    materialName =
                                        sourceStock.Material.Name;

                                    unitOfMeasure =
                                        sourceStock.Material.UnitOfMeasure;
                                    var transferOut = new StockMovement
                                    {
                                        CompanyId = sourceStock.CompanyId,
                                        StockItemId = sourceStock.Id,
                                        MovementType = StockMovementType.TransferOut,
                                        MovementDateUtc = request.TransferDateUtc,
                                        Quantity = request.Quantity,

                                        StockBalanceBefore = sourceQuantityBefore,
                                        StockBalanceAfter = sourceQuantityAfter,

                                        UnitCost = unitCost,
                                        ReferenceType = "StockTransfer",
                                        ReferenceNumber = normalizedTransferNumber,
                                        Remarks = BuildRemarks(request)
                                    };

                                    _dbContext.StockMovements.Add(
                                        transferOut);

                                    await _dbContext.SaveChangesAsync(
                                        cancellationToken);

                                    var transferIn = new StockMovement
                                    {
                                        CompanyId = destinationStock.CompanyId,
                                        StockItemId = destinationStock.Id,

                                        MovementType = StockMovementType.TransferIn,
                                        MovementDateUtc = request.TransferDateUtc,

                                        Quantity = request.Quantity,

                                        StockBalanceBefore = destinationQuantityBefore,
                                        StockBalanceAfter = destinationQuantityAfter,

                                        UnitCost = unitCost,

                                        ReferenceType = "StockTransfer",
                                        ReferenceId = transferOut.Id,
                                        ReferenceNumber = normalizedTransferNumber,

                                        Remarks = BuildRemarks(request)
                                    };

                                    _dbContext.StockMovements.Add(
                                        transferIn);

                                    await _dbContext.SaveChangesAsync(
                                        cancellationToken);

                                    transferOutMovementId =
                                        transferOut.Id;

                                    transferInMovementId =
                                        transferIn.Id;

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

        return new StockTransferResponse
        {
            Id = transferOutMovementId,

            TransferOutMovementId = transferOutMovementId,
            TransferInMovementId = transferInMovementId,

            SourceConstructionSiteId = request.SourceConstructionSiteId,
            DestinationConstructionSiteId = request.DestinationConstructionSiteId,

            FromSiteId = request.SourceConstructionSiteId,
            ToSiteId = request.DestinationConstructionSiteId,

            SourceSiteName = sourceSiteName,
            DestinationSiteName = destinationSiteName,

            FromSiteName = sourceSiteName,
            ToSiteName = destinationSiteName,

            MaterialId = materialId,
            MaterialCode = materialCode,
            MaterialName = materialName,
            UnitOfMeasure = unitOfMeasure,

            Quantity = request.Quantity,
            UnitCost = unitCost,

            SourceQuantityBefore = sourceQuantityBefore,
            SourceQuantityAfter = sourceQuantityAfter,

            DestinationQuantityBefore = destinationQuantityBefore,
            DestinationQuantityAfter = destinationQuantityAfter,



            TransferDateUtc = request.TransferDateUtc,

            TransferNumber = normalizedTransferNumber,
            ReferenceNumber = normalizedTransferNumber,

            Status = "Completed",
            Remarks = request.Remarks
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
            ?? throw new StockTransferManagementException(
                "Current user was not found.");
    }

    private static void ValidateRequest(
        CreateStockTransferRequest request)
    {
        if (request.SourceConstructionSiteId == Guid.Empty)
        {
            throw new StockTransferManagementException(
                "Source construction site is required.");
        }

        if (request.DestinationConstructionSiteId == Guid.Empty)
        {
            throw new StockTransferManagementException(
                "Destination construction site is required.");
        }

        if (request.SourceConstructionSiteId ==
            request.DestinationConstructionSiteId)
        {
            throw new StockTransferManagementException(
                "Source and destination construction sites must be different.");
        }

        if (request.MaterialId == Guid.Empty)
        {
            throw new StockTransferManagementException(
                "Material is required.");
        }

        if (request.Quantity <= 0)
        {
            throw new StockTransferManagementException(
                "Transfer quantity must be greater than zero.");
        }

        if (request.TransferDateUtc == default)
        {
            throw new StockTransferManagementException(
                "Transfer date is required.");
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

        throw new StockTransferManagementException(
            "You are not authorized to view stock transfers.");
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

        throw new StockTransferManagementException(
            "You are not authorized to manage stock transfers.");
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new StockTransferManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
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
            throw new StockTransferManagementException(
                "You are not authorized to access this company stock.");
        }
    }

    private static bool IsSuperAdmin(
        User actor)
    {
        return HasRole(actor, AppRoles.SuperAdmin);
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
        CreateStockTransferRequest request)
    {
        var parts = new List<string>();

        var requestedBy =
            Clean(request.RequestedBy);

        var approvedBy =
            Clean(request.ApprovedBy);

        var remarks =
            Clean(request.Remarks);

        if (requestedBy is not null)
        {
            parts.Add(
                $"Requested By: {requestedBy}");
        }

        if (approvedBy is not null)
        {
            parts.Add(
                $"Approved By: {approvedBy}");
        }

        if (remarks is not null)
        {
            parts.Add(remarks);
        }

        return parts.Count == 0
            ? null
            : string.Join(" | ", parts);
    }
}