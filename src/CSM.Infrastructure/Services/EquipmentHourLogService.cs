using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentHourLogs;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Equipment;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public class EquipmentHourLogService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EquipmentHourLogService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<List<EquipmentHourLogResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? equipmentId,
        CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Equipment_View,
            cancellationToken);

        var query = _dbContext.EquipmentHourLogs
            .AsNoTracking()
            .Include(x => x.Equipment)
            .Where(x => !x.IsDeleted)
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
            query = query.Where(x => !x.IsDeleted);
        }
        else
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
                    x => x.ProjectId.HasValue &&
                         assignedSiteIds.Contains(x.ProjectId.Value));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                query = query.Where(_ => false);
            }
        }

        if (equipmentId.HasValue)
        {
            query = query.Where(x => x.EquipmentId == equipmentId.Value);
        }

        return await query
            .OrderByDescending(x => x.LoggedAtUtc)
            .Select(x => new EquipmentHourLogResponse(
                x.Id,
                x.EquipmentId,
                x.Equipment.EquipmentCode,
                x.Equipment.Name,
                x.LoggedAtUtc,
                x.PreviousMeterReading,
                x.CurrentMeterReading,
                x.HoursWorked,
                x.OperatorEmployeeId,
                x.OperatorName,
                x.ProjectId,
                x.ProjectName,
                x.Activity,
                x.Remarks))
            .ToListAsync(cancellationToken);
    }

    public async Task<EquipmentHourLogResponse> CreateAsync(
        Guid currentUserId,
        CreateEquipmentHourLogRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Equipment_Manage,
            cancellationToken);

        var logDateUtc = request.LogDateUtc.Kind switch
        {
            DateTimeKind.Local => request.LogDateUtc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(
                request.LogDateUtc, DateTimeKind.Utc),
            _ => request.LogDateUtc
        };

        var equipmentQuery = _dbContext.Equipment.AsQueryable();

        if (IsSuperAdmin(actor))
            equipmentQuery = equipmentQuery.IgnoreQueryFilters();

        var equipment = await equipmentQuery.FirstOrDefaultAsync(
            x => x.Id == request.EquipmentId &&
                 x.IsActive &&
                 !x.IsDeleted,
            cancellationToken)
            ?? throw new EquipmentManagementException(
                $"Active equipment was not found. EquipmentId={request.EquipmentId}");

        var companyId = IsSuperAdmin(actor)
            ? equipment.CompanyId
            : GetActorCompanyId(actor);

        EnsureCompanyAccess(actor, equipment.CompanyId);

        var siteQuery = _dbContext.ConstructionSites.AsQueryable();

        if (IsSuperAdmin(actor))
            siteQuery = siteQuery.IgnoreQueryFilters();

        var site = await siteQuery.SingleOrDefaultAsync(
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
                "Equipment hour logs cannot be recorded at completed or closed construction sites.");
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

        var hoursWorked = request.CurrentMeter - request.PreviousMeter;

        if (hoursWorked < 0)
        {
            throw new EquipmentManagementException(
                "Current meter cannot be less than previous meter.");
        }

        var entity = new EquipmentHourLog
        {
            CompanyId = companyId,
            EquipmentId = equipment.Id,
            ProjectId = site.Id,
            ProjectName = site.Name,
            LoggedAtUtc = logDateUtc,
            OperatorName = request.OperatorName,
            Activity = request.Activity,
            PreviousMeterReading = request.PreviousMeter,
            CurrentMeterReading = request.CurrentMeter,
            HoursWorked = hoursWorked,
            Remarks = request.Remarks
        };

        _dbContext.EquipmentHourLogs.Add(entity);
        equipment.CurrentMeterReading = request.CurrentMeter;

        await _dbContext.SaveChangesAsync(cancellationToken);

        entity.Equipment = equipment;

        return Map(entity);
    }

    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
            currentUserId,
            permission.ToString(),
            cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not authorized to perform this equipment hour log operation.");
        }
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
            return;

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

    private static EquipmentHourLogResponse Map(EquipmentHourLog log)
    {
        return new EquipmentHourLogResponse(
            log.Id,
            log.EquipmentId,
            log.Equipment.EquipmentCode,
            log.Equipment.Name,
            log.LoggedAtUtc,
            log.PreviousMeterReading,
            log.CurrentMeterReading,
            log.HoursWorked,
            log.OperatorEmployeeId,
            log.OperatorName,
            log.ProjectId,
            log.ProjectName,
            log.Activity,
            log.Remarks);
    }
}
