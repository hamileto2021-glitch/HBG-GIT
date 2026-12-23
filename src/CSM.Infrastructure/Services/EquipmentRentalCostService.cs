using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentRentalCosts;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Equipment;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class EquipmentRentalCostService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EquipmentRentalCostService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<EquipmentRentalCostResponse>> GetAllAsync(
        Guid userId,
        Guid? equipmentId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                userId, "Equipment_View", cancellationToken))
            throw new EquipmentManagementException(
                "You are not authorized to view equipment rental costs.");

        var query = _dbContext.EquipmentRentalCosts
            .AsNoTracking()
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(x => x.CompanyId == companyId);

            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext, actor, companyId, cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(x => assignedSiteIds.Contains(x.SiteId));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                query = query.Where(_ => false);
            }
        }

        if (equipmentId.HasValue)
            query = query.Where(x => x.EquipmentId == equipmentId.Value);

        var records = await query
            .OrderByDescending(x => x.RentalStartDate)
            .ToListAsync(cancellationToken);

        return records.Select(Map).ToList();
    }

    public async Task<EquipmentRentalCostResponse> CreateAsync(
        Guid userId,
        CreateEquipmentRentalCostRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                userId, "Equipment_Manage", cancellationToken))
            throw new EquipmentManagementException(
                "You are not authorized to manage equipment rental costs.");

        ValidateDates(
            request.RentalStartDate,
            request.RentalEndDate);

        ValidateAmounts(
            request.RentalRate,
            request.TotalCost,
            request.RentalRateUnit,
            request.CurrencyCode);

        var equipment = await _dbContext.Equipment
            .SingleOrDefaultAsync(
                x => x.Id == request.EquipmentId && x.IsActive,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Active equipment was not found.");

        var companyId = IsSuperAdmin(actor)
            ? equipment.CompanyId
            : GetActorCompanyId(actor);

        EnsureCompanyAccess(actor, equipment.CompanyId);

        var site = await _dbContext.ConstructionSites
            .SingleOrDefaultAsync(
                x => x.Id == request.SiteId &&
                     x.CompanyId == companyId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Construction site was not found in the selected company.");

        if (site.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentManagementException(
                "Equipment rental costs cannot be recorded at completed or closed construction sites.");
        }

        var hasActiveAssignment = await _dbContext.EquipmentAssignments
            .AnyAsync(x =>
                x.EquipmentId == equipment.Id &&
                x.ConstructionSiteId == site.Id &&
                x.CompanyId == companyId &&
                x.ReleasedAtUtc == null &&
                !x.IsDeleted,
                cancellationToken);

        if (!hasActiveAssignment)
            throw new EquipmentManagementException(
                "Equipment must have an active assignment to the selected construction site.");

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext, actor, companyId, site.Id, cancellationToken))
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");

        await EnsureNoOverlappingRentalAsync(
            equipment.Id,
            companyId,
            NormalizeUtc(request.RentalStartDate),
            NormalizeUtc(request.RentalEndDate),
            null,
            cancellationToken);

        var entity = new EquipmentRentalCost
        {
            CompanyId = companyId,
            EquipmentId = equipment.Id,
            SiteId = site.Id,
            SiteName = site.Name,
            RentalStartDate = NormalizeUtc(request.RentalStartDate),
            RentalEndDate = NormalizeUtc(request.RentalEndDate),
            RentalRate = request.RentalRate,
            RentalRateUnit = request.RentalRateUnit.Trim(),
            TotalCost = request.TotalCost,
            CurrencyCode = request.CurrencyCode.Trim().ToUpperInvariant(),
            SupplierName = Clean(request.SupplierName),
            InvoiceNumber = Clean(request.InvoiceNumber),
            Remarks = Clean(request.Remarks)
        };

        _dbContext.EquipmentRentalCosts.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);
        entity.Equipment = equipment;

        return Map(entity);
    }

    public async Task<EquipmentRentalCostResponse> UpdateAsync(
        Guid userId,
        Guid rentalCostId,
        UpdateEquipmentRentalCostRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                userId, "Equipment_Manage", cancellationToken))
            throw new EquipmentManagementException(
                "You are not authorized to manage equipment rental costs.");

        ValidateDates(
            request.RentalStartDate,
            request.RentalEndDate);

        ValidateAmounts(
            request.RentalRate,
            request.TotalCost,
            request.RentalRateUnit,
            request.CurrencyCode);

        var query = _dbContext.EquipmentRentalCosts
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
            query = query.Where(
                x => x.CompanyId == GetActorCompanyId(actor));

        var record = await query.SingleOrDefaultAsync(
            x => x.Id == rentalCostId,
            cancellationToken)
            ?? throw new EquipmentManagementException(
                "Equipment rental cost was not found.",
                ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, record.CompanyId);

        var existingSite = await _dbContext.ConstructionSites
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                x => x.Id == record.SiteId &&
                     x.CompanyId == record.CompanyId,
                cancellationToken);

        if (existingSite is null ||
            existingSite.IsDeleted ||
            !existingSite.IsActive ||
            existingSite.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentManagementException(
                "Equipment rental costs cannot be updated for inactive, completed, or closed construction sites.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext, actor, record.CompanyId,
                record.SiteId, cancellationToken))
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");

        var rentalStartDate = NormalizeUtc(request.RentalStartDate);
        var rentalEndDate = NormalizeUtc(request.RentalEndDate);

        await EnsureNoOverlappingRentalAsync(
            record.EquipmentId,
            record.CompanyId,
            rentalStartDate,
            rentalEndDate,
            record.Id,
            cancellationToken);

        record.RentalStartDate = rentalStartDate;
        record.RentalEndDate = NormalizeUtc(request.RentalEndDate);
        record.RentalRate = request.RentalRate;
        record.RentalRateUnit = request.RentalRateUnit.Trim();
        record.TotalCost = request.TotalCost;
        record.CurrencyCode = request.CurrencyCode.Trim().ToUpperInvariant();
        record.SupplierName = Clean(request.SupplierName);
        record.InvoiceNumber = Clean(request.InvoiceNumber);
        record.Remarks = Clean(request.Remarks);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return Map(record);
    }

    public async Task<EquipmentRentalCostResponse> GetByIdAsync(
        Guid userId,
        Guid rentalCostId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                userId, "Equipment_View", cancellationToken))
            throw new EquipmentManagementException(
                "You are not authorized to view equipment rental costs.");

        var query = _dbContext.EquipmentRentalCosts
            .AsNoTracking()
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
            query = query.Where(
                x => x.CompanyId == GetActorCompanyId(actor));

        var record = await query.SingleOrDefaultAsync(
            x => x.Id == rentalCostId,
            cancellationToken)
            ?? throw new EquipmentManagementException(
                "Equipment rental cost was not found.",
                ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, record.CompanyId);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext, actor, record.CompanyId,
                record.SiteId, cancellationToken))
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");

        return Map(record);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
            .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Current user was not found or is inactive.");
    }

    private async Task EnsureNoOverlappingRentalAsync(
        Guid equipmentId,
        Guid companyId,
        DateTime rentalStartDate,
        DateTime rentalEndDate,
        Guid? excludedRentalCostId,
        CancellationToken cancellationToken)
    {
        var hasOverlap = await _dbContext.EquipmentRentalCosts
            .AnyAsync(x =>
                x.CompanyId == companyId &&
                x.EquipmentId == equipmentId &&
                (!excludedRentalCostId.HasValue ||
                 x.Id != excludedRentalCostId.Value) &&
                x.RentalStartDate <= rentalEndDate &&
                x.RentalEndDate >= rentalStartDate,
                cancellationToken);

        if (hasOverlap)
            throw new EquipmentManagementException(
                "This equipment already has a rental cost recorded for an overlapping period. Choose a different rental period.");
    }

    private static void ValidateDates(DateTime start, DateTime end)
    {
        if (end < start)
            throw new EquipmentManagementException(
                "Rental end date cannot be earlier than rental start date.");
    }

    private static void ValidateAmounts(
        decimal rate,
        decimal total,
        string rateUnit,
        string currency)
    {
        if (rate <= 0 || total <= 0)
            throw new EquipmentManagementException(
                "Rental rate and total cost must be greater than zero.");

        if (string.IsNullOrWhiteSpace(rateUnit) || rateUnit.Trim().Length > 30)
            throw new EquipmentManagementException(
                "A valid rental rate unit is required.");

        if (!string.Equals(currency?.Trim(), "ETB", StringComparison.OrdinalIgnoreCase))
            throw new EquipmentManagementException(
                "Only ETB is supported for equipment rental costs.");
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Local => value.ToUniversalTime(),
            DateTimeKind.Unspecified =>
                DateTime.SpecifyKind(value, DateTimeKind.Utc),
            _ => value
        };

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Guid GetActorCompanyId(User actor) =>
        actor.CompanyId
        ?? throw new EquipmentManagementException(
            "Current user is not assigned to a company.");

    private static void EnsureCompanyAccess(User actor, Guid companyId)
    {
        if (IsSuperAdmin(actor))
            return;

        if (actor.CompanyId != companyId)
            throw new EquipmentManagementException(
                "You are not authorized to access this company's equipment.");
    }

    private static bool IsSuperAdmin(User actor) =>
        actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

    private static EquipmentRentalCostResponse Map(
        EquipmentRentalCost record) =>
        new(
            record.Id,
            record.EquipmentId,
            record.Equipment.EquipmentCode,
            record.Equipment.Name,
            record.SiteId,
            record.SiteName,
            record.RentalStartDate,
            record.RentalEndDate,
            record.RentalRate,
            record.RentalRateUnit,
            record.TotalCost,
            record.CurrencyCode,
            record.SupplierName,
            record.InvoiceNumber,
            record.Remarks);
}
