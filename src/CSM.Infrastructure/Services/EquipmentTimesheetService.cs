using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentTimesheets;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Equipment;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class EquipmentTimesheetService
{
    private readonly ApplicationDbContext _db;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EquipmentTimesheetService(
        ApplicationDbContext db,
        IPermissionEvaluator permissionEvaluator)
    {
        _db = db;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<EquipmentTimesheetResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? equipmentId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Equipment_View.ToString(),
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not authorized to view equipment timesheets.");
        }
        var query = _db.EquipmentTimesheets
            .AsNoTracking()
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            var companyId = GetActorCompanyId(actor);
            query = query.Where(x => x.CompanyId == companyId);

            var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
                _db,
                actor,
                companyId,
                cancellationToken);

            if (assignedSiteIds.Count > 0)
            {
                query = query.Where(x => assignedSiteIds.Contains(x.SiteId));
            } else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
        {
            query = query.Where(_ => false);
        }
        }

        if (equipmentId.HasValue)
        {
            query = query.Where(x => x.EquipmentId == equipmentId.Value);
        }

        var items = await query
            .OrderByDescending(x => x.WorkDate)
            .ToListAsync(cancellationToken);

        return items
            .Select(item => Map(item, item.Equipment))
            .ToList();
    }

    public async Task<EquipmentTimesheetResponse> CreateAsync(
        Guid currentUserId,
        CreateEquipmentTimesheetRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Equipment_Manage.ToString(),
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not authorized to manage equipment timesheets.");
        }

        var equipment = await _db.Equipment
            .SingleOrDefaultAsync(
                x => x.Id == request.EquipmentId && x.IsActive,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Active equipment was not found.");

        var companyId = IsSuperAdmin(actor)
            ? equipment.CompanyId
            : GetActorCompanyId(actor);

        EnsureCompanyAccess(actor, equipment.CompanyId);

        var site = await _db.ConstructionSites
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
                "Equipment timesheets cannot be recorded at completed or closed construction sites.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                companyId,
                site.Id,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");
        }

        var hasActiveAssignment = await _db.EquipmentAssignments
            .AnyAsync(
                x =>
                    x.EquipmentId == equipment.Id &&
                    x.CompanyId == companyId &&
                    x.ConstructionSiteId == site.Id &&
                    x.ReleasedAtUtc == null,
                cancellationToken);

        if (!hasActiveAssignment)
        {
            throw new EquipmentManagementException(
                "Equipment is not actively assigned to the selected site.");
        }

        var workedHours = CalculateWorkedHours(request);

        var entity = new EquipmentTimesheet
        {
            CompanyId = companyId,
            EquipmentId = equipment.Id,
            SiteId = site.Id,
            WorkDate = DateOnly.FromDateTime(request.WorkDate),
            OperatorName = request.OperatorName,
            Shift = request.Shift,
            StartTime = TimeOnly.FromTimeSpan(request.StartTime),
            EndTime = TimeOnly.FromTimeSpan(request.EndTime),
            BreakMinutes = request.BreakMinutes,
            WorkedHours = workedHours,
            Activity = request.Activity,
            Remarks = request.Remarks
        };

        _db.EquipmentTimesheets.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);

        return Map(entity, equipment);
    }

    public async Task<EquipmentTimesheetResponse> GetByIdAsync(
        Guid currentUserId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Equipment_View.ToString(),
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not authorized to view equipment timesheets.");
        }
        var query = _db.EquipmentTimesheets
            .AsNoTracking()
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        var item = await query.SingleOrDefaultAsync(
            x => x.Id == id,
            cancellationToken)
            ?? throw new EquipmentManagementException("Timesheet not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, item.CompanyId);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                item.CompanyId,
                item.SiteId,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");
        }

        return Map(item, item.Equipment);
    }

    public async Task<EquipmentTimesheetResponse> UpdateAsync(
        Guid currentUserId,
        Guid id,
        CreateEquipmentTimesheetRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Equipment_Manage.ToString(),
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not authorized to manage equipment timesheets.");
        }
        var query = _db.EquipmentTimesheets
            .Include(x => x.Equipment)
            .AsQueryable();

        if (!IsSuperAdmin(actor))
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        var item = await query.SingleOrDefaultAsync(
            x => x.Id == id,
            cancellationToken)
            ?? throw new EquipmentManagementException("Timesheet not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, item.CompanyId);

        var existingSite = await _db.ConstructionSites
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                x => x.Id == item.SiteId &&
                     x.CompanyId == item.CompanyId,
                cancellationToken);

        if (existingSite is null ||
            existingSite.IsDeleted ||
            !existingSite.IsActive ||
            existingSite.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentManagementException(
                "Equipment timesheets cannot be updated for inactive, completed, or closed construction sites.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                item.CompanyId,
                item.SiteId,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to this site's equipment scope.");
        }

        var site = await _db.ConstructionSites
            .SingleOrDefaultAsync(
                x =>
                    x.Id == request.SiteId &&
                    x.CompanyId == item.CompanyId &&
                    x.IsActive &&
                    !x.IsDeleted,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Construction site was not found in the current company.");

        if (site.Status is SiteStatus.Completed or SiteStatus.Closed)
        {
            throw new EquipmentManagementException(
                "Equipment timesheets cannot be moved to completed or closed construction sites.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                item.CompanyId,
                site.Id,
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not assigned to the selected site's equipment scope.");
        }

        var equipment = await _db.Equipment
            .SingleOrDefaultAsync(
                x =>
                    x.Id == request.EquipmentId &&
                    x.CompanyId == item.CompanyId &&
                    x.IsActive,
                cancellationToken)
            ?? throw new EquipmentManagementException(
                "Active equipment was not found in the current company.");

        var hasActiveAssignment = await _db.EquipmentAssignments
            .AnyAsync(
                x =>
                    x.EquipmentId == equipment.Id &&
                    x.CompanyId == item.CompanyId &&
                    x.ConstructionSiteId == site.Id &&
                    x.ReleasedAtUtc == null,
                cancellationToken);

        if (!hasActiveAssignment)
        {
            throw new EquipmentManagementException(
                "Equipment is not actively assigned to the selected site.");
        }

        item.EquipmentId = equipment.Id;
        item.Equipment = equipment;
        item.SiteId = site.Id;
        item.WorkDate = DateOnly.FromDateTime(request.WorkDate);
        item.OperatorName = request.OperatorName;
        item.Shift = request.Shift;
        item.StartTime = TimeOnly.FromTimeSpan(request.StartTime);
        item.EndTime = TimeOnly.FromTimeSpan(request.EndTime);
        item.BreakMinutes = request.BreakMinutes;
        item.Activity = request.Activity;
        item.Remarks = request.Remarks;
        item.WorkedHours = CalculateWorkedHours(request);

        await _db.SaveChangesAsync(cancellationToken);
        return Map(item, equipment);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await _db.Users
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

    private static decimal CalculateWorkedHours(
        CreateEquipmentTimesheetRequest request)
    {
        var duration = request.EndTime - request.StartTime;
        if (duration < TimeSpan.Zero)
        {
            duration = duration.Add(TimeSpan.FromDays(1));
        }

        return Math.Round(
            Math.Max(0m, (decimal)duration.TotalHours - request.BreakMinutes / 60m),
            2);
    }

    private static EquipmentTimesheetResponse Map(
        EquipmentTimesheet item,
        global::CSM.Domain.Entities.Procurement.Equipment equipment)
    {
        return new EquipmentTimesheetResponse(
            item.Id,
            item.EquipmentId,
            equipment.EquipmentCode,
            equipment.Name,
            item.SiteId,
            "",
            item.WorkDate.ToDateTime(TimeOnly.MinValue),
            item.OperatorName,
            item.Shift,
            item.StartTime.ToTimeSpan(),
            item.EndTime.ToTimeSpan(),
            item.BreakMinutes,
            item.WorkedHours,
            item.Activity,
            item.Remarks);
    }

}
