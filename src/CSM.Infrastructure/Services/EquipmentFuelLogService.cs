using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentFuelLogs;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Equipment;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public class EquipmentFuelLogService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EquipmentFuelLogService(ApplicationDbContext dbContext, IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<EquipmentFuelLogResponse>> GetAllAsync(
        Guid userId,
        Guid? equipmentId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);
        if (!await _permissionEvaluator.HasPermissionAsync(userId, GranularPermission.Equipment_View.ToString(), cancellationToken))
            throw new EquipmentManagementException("You are not authorized to view equipment fuel logs.");
        var query = _dbContext.EquipmentFuelLogs
            .AsNoTracking()
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(x => x.CompanyId == companyId);

            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _dbContext,
                actor,
                companyId,
                cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(
                    x => x.SiteId.HasValue &&
                         assignedSiteIds.Contains(x.SiteId.Value));
            } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        if (equipmentId.HasValue)
        {
            query = query.Where(x => x.EquipmentId == equipmentId.Value);
        }

        var logs = await query
            .OrderByDescending(x => x.RefueledAtUtc)
            .ToListAsync(cancellationToken);

        return logs.Select(Map).ToList();
    }

    public async Task<EquipmentFuelLogResponse> CreateAsync(
        Guid userId,
        CreateEquipmentFuelLogRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);
        if (!await _permissionEvaluator.HasPermissionAsync(userId, GranularPermission.Equipment_Manage.ToString(), cancellationToken))
            throw new EquipmentManagementException("You are not authorized to manage equipment fuel logs.");

        request.RefueledAtUtc = request.RefueledAtUtc.Kind switch
        {
            DateTimeKind.Local => request.RefueledAtUtc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(
                request.RefueledAtUtc, DateTimeKind.Utc),
            _ => request.RefueledAtUtc
        };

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
                x =>
                    x.Id == request.SiteId &&
                    x.CompanyId == companyId &&
                    x.IsActive &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Construction site was not found in the selected company.");

        if (site.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentManagementException(
                "Fuel logs cannot be recorded at completed or closed construction sites.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                companyId,
                site.Id,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");
        }

        var hasActiveAssignment = await _dbContext.EquipmentAssignments
            .AnyAsync(
                x => x.EquipmentId == equipment.Id &&
                     x.CompanyId == companyId &&
                     x.ConstructionSiteId == site.Id &&
                     x.ReleasedAtUtc == null,
                cancellationToken);

        if (!hasActiveAssignment)
        {
            throw new EquipmentManagementException(
                "Equipment is not actively assigned to the selected site.");
        }

        var entity = new EquipmentFuelLog
        {
            CompanyId = companyId,
            EquipmentId = equipment.Id,
            SiteId = site.Id,
            SiteName = site.Name,
            RefueledAtUtc = request.RefueledAtUtc,
            Liters = request.Liters,
            UnitPrice = request.UnitPrice,
            TotalCost = request.Liters * request.UnitPrice,
            MeterReading = request.MeterReading,
            FuelType = request.FuelType,
            SupplierName = request.SupplierName,
            InvoiceNumber = request.InvoiceNumber,
            Remarks = request.Remarks
        };

        _dbContext.EquipmentFuelLogs.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);
        entity.Equipment = equipment;

        return Map(entity);
    }

    public async Task<EquipmentFuelLogResponse> UpdateAsync(
        Guid userId,
        Guid fuelLogId,
        UpdateEquipmentFuelLogRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);
        if (!await _permissionEvaluator.HasPermissionAsync(userId, GranularPermission.Equipment_Manage.ToString(), cancellationToken))
            throw new EquipmentManagementException("You are not authorized to manage equipment fuel logs.");
        var query = _dbContext.EquipmentFuelLogs
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        var log = await query.SingleOrDefaultAsync(
            x => x.Id == fuelLogId,
            cancellationToken)
            ?? throw new EquipmentManagementException("Fuel log was not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, log.CompanyId);

        var existingSite = await _dbContext.ConstructionSites
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                x => x.Id == log.SiteId &&
                     x.CompanyId == log.CompanyId,
                cancellationToken);

        if (existingSite is null ||
            existingSite.IsDeleted ||
            !existingSite.IsActive ||
            existingSite.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentManagementException(
                "Fuel logs cannot be updated for inactive, completed, or closed construction sites.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                log.CompanyId,
                log.SiteId,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");
        }

        log.RefueledAtUtc = request.RefueledAtUtc;
        log.Liters = request.Liters;
        log.UnitPrice = request.UnitPrice;
        log.TotalCost = request.Liters * request.UnitPrice;
        log.MeterReading = request.MeterReading;
        log.FuelType = request.FuelType;
        log.SupplierName = request.SupplierName;
        log.InvoiceNumber = request.InvoiceNumber;
        log.Remarks = request.Remarks;

        await _dbContext.SaveChangesAsync(cancellationToken);
        return Map(log);
    }

    public async Task<EquipmentFuelLogResponse> GetByIdAsync(
        Guid userId,
        Guid fuelLogId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(userId, cancellationToken);
        if (!await _permissionEvaluator.HasPermissionAsync(userId, GranularPermission.Equipment_View.ToString(), cancellationToken))
            throw new EquipmentManagementException("You are not authorized to view equipment fuel logs.");
        var query = _dbContext.EquipmentFuelLogs
            .AsNoTracking()
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        var log = await query.SingleOrDefaultAsync(
            x => x.Id == fuelLogId,
            cancellationToken)
            ?? throw new EquipmentManagementException("Fuel log was not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, log.CompanyId);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                log.CompanyId,
                log.SiteId,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");
        }

        return Map(log);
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

    private static Guid GetActorCompanyId(User actor)
    {
        return actor.CompanyId
            ?? throw new EquipmentManagementException(
                "Current user is not assigned to a company.");
    }

    private static void EnsureCompanyAccess(User actor, Guid companyId)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (actor.CompanyId != companyId)
        {
            throw new EquipmentManagementException(
                "You are not authorized to access this company's equipment.");
        }
    }

    private static bool IsSuperAdmin(User actor) =>
        actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

    private static EquipmentFuelLogResponse Map(EquipmentFuelLog log)
    {
        return new EquipmentFuelLogResponse(
            log.Id,
            log.EquipmentId,
            log.Equipment.EquipmentCode,
            log.Equipment.Name,
            log.SiteId,
            log.SiteName,
            log.RefueledAtUtc,
            log.Liters,
            log.UnitPrice,
            log.TotalCost,
            log.MeterReading,
            log.FuelType,
            log.SupplierName,
            log.InvoiceNumber,
            log.Remarks);
    }
}
