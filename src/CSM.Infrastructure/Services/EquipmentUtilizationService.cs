using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentUtilization;
using CSM.Domain.Enums;
using CSM.Infrastructure.Security;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public class EquipmentUtilizationService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public EquipmentUtilizationService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<EquipmentUtilizationResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? companyId,
        IReadOnlyCollection<Guid>? authorizedSiteIds,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Equipment_View.ToString(),
                cancellationToken))
        {
            throw new EquipmentManagementException(
                "You are not authorized to view equipment utilization.");
        }

        var equipmentQuery = _dbContext.Equipment
            .AsNoTracking()
            .AsQueryable();

        var assignmentQuery = _dbContext.EquipmentAssignments
            .AsNoTracking()
            .Include(x => x.ConstructionSite)
            .AsQueryable();

        var hourLogQuery = _dbContext.EquipmentHourLogs
            .AsNoTracking()
            .AsQueryable();

        var fuelLogQuery = _dbContext.EquipmentFuelLogs
            .AsNoTracking()
            .AsQueryable();

        var downtimeQuery = _dbContext.EquipmentDowntimeRecords
            .AsNoTracking()
            .AsQueryable();

        var maintenanceQuery = _dbContext.EquipmentMaintenanceRecords
            .AsNoTracking()
            .AsQueryable();

        if (companyId.HasValue)
        {
            var id = companyId.Value;
            equipmentQuery = equipmentQuery.Where(x => x.CompanyId == id);
            assignmentQuery = assignmentQuery.Where(x => x.CompanyId == id);
            hourLogQuery = hourLogQuery.Where(x => x.CompanyId == id);
            fuelLogQuery = fuelLogQuery.Where(x => x.CompanyId == id);
            downtimeQuery = downtimeQuery.Where(x => x.CompanyId == id);
            maintenanceQuery = maintenanceQuery.Where(x => x.CompanyId == id);
        }

        if (authorizedSiteIds is not null)
        {
            equipmentQuery = equipmentQuery.Where(e =>
                _dbContext.EquipmentAssignments.Any(assignment =>
                    assignment.EquipmentId == e.Id &&
                    (!companyId.HasValue || assignment.CompanyId == companyId.Value) &&
                    assignment.ReleasedAtUtc == null &&
                    authorizedSiteIds.Contains(assignment.ConstructionSiteId)));

            assignmentQuery = assignmentQuery.Where(
                x => authorizedSiteIds.Contains(x.ConstructionSiteId));

            downtimeQuery = downtimeQuery.Where(
                x => x.ConstructionSiteId.HasValue &&
                     authorizedSiteIds.Contains(x.ConstructionSiteId.Value));

            fuelLogQuery = fuelLogQuery.Where(
                x => x.SiteId.HasValue &&
                     authorizedSiteIds.Contains(x.SiteId.Value));

            hourLogQuery = hourLogQuery.Where(
                x => x.ProjectId.HasValue &&
                     authorizedSiteIds.Contains(x.ProjectId.Value));
        }

        var equipment = await equipmentQuery.ToListAsync(cancellationToken);
        var equipmentIds = equipment.Select(x => x.Id).ToList();

        assignmentQuery = assignmentQuery.Where(x => equipmentIds.Contains(x.EquipmentId));
        hourLogQuery = hourLogQuery.Where(x => equipmentIds.Contains(x.EquipmentId));
        fuelLogQuery = fuelLogQuery.Where(x => equipmentIds.Contains(x.EquipmentId));
        downtimeQuery = downtimeQuery.Where(x => equipmentIds.Contains(x.EquipmentId));
        maintenanceQuery = maintenanceQuery.Where(x => equipmentIds.Contains(x.EquipmentId));

        var assignments = await assignmentQuery.ToListAsync(cancellationToken);
        var hourLogs = await hourLogQuery.ToListAsync(cancellationToken);
        var fuelLogs = await fuelLogQuery.ToListAsync(cancellationToken);
        var downtime = await downtimeQuery.ToListAsync(cancellationToken);
        var maintenance = await maintenanceQuery.ToListAsync(cancellationToken);

        var result = equipment.Select(e =>
        {
            var assignment = assignments
                .Where(x => x.EquipmentId == e.Id && x.ReleasedAtUtc == null)
                .OrderByDescending(x => x.AssignedAtUtc)
                .FirstOrDefault();

            var hours = hourLogs
                .Where(x => x.EquipmentId == e.Id)
                .Sum(x => x.HoursWorked);

            var fuel = fuelLogs
                .Where(x => x.EquipmentId == e.Id)
                .Sum(x => x.Liters);

            var down = downtime
                .Where(x => x.EquipmentId == e.Id)
                .Sum(x =>
                {
                    var end = x.EndedAtUtc ?? DateTime.UtcNow;
                    return (decimal)(end - x.StartedAtUtc).TotalHours;
                });

            var cost = maintenance
                .Where(x => x.EquipmentId == e.Id)
                .Sum(x => x.Cost ?? 0);

            return new EquipmentUtilizationResponse(
                e.Id,
                e.EquipmentCode,
                e.Name,
                assignment?.ConstructionSiteId,
                assignment?.ConstructionSite?.Name,
                hours,
                fuel,
                down,
                cost);
        }).ToList();

        return result;
    }
}
