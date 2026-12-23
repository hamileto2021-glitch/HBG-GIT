using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.DailyProgressTaskEntries;
using CSM.Application.Projects.DailyProgressTaskEntries.Dtos;
using CSM.Application.Projects.Tasks;
using CSM.Application.Projects.Tasks.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public class DailyProgressTaskEntryService : IDailyProgressTaskEntryService
{
    private readonly ApplicationDbContext _db;
    private readonly IPermissionEvaluator _permissionEvaluator;
    private readonly IWorkTaskService _workTaskService;

    public DailyProgressTaskEntryService(
        ApplicationDbContext db,
        IPermissionEvaluator permissionEvaluator,
        IWorkTaskService workTaskService)
    {
        _db = db;
        _permissionEvaluator = permissionEvaluator;
        _workTaskService = workTaskService;
    }

    public async Task<DailyProgressTaskEntryResponse> CreateAsync(
        Guid currentUserId,
        CreateDailyProgressTaskEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Projects_DailyProgress_Create, cancellationToken);

        var logQuery = _db.DailyProgressLogs
            .Include(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            logQuery = logQuery.IgnoreQueryFilters();

        var log = await logQuery.FirstOrDefaultAsync(
            x => x.Id == request.DailyProgressLogId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Daily log not found.", ManagementErrorType.NotFound);

        if (log.Project.CompanyId != log.CompanyId)
            throw new DailyProgressLogManagementException(
                "The daily log has an invalid company relationship.");

        var taskQuery = _db.WorkTasks
            .Include(x => x.Project)
            .Include(x => x.ProjectPhase)
                .ThenInclude(x => x!.Tasks)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            taskQuery = taskQuery.IgnoreQueryFilters();

        var task = await taskQuery.FirstOrDefaultAsync(
            x => x.Id == request.WorkTaskId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Task not found.", ManagementErrorType.NotFound);

        if (task.CompanyId != log.CompanyId ||
            task.ProjectId != log.ProjectId ||
            task.Project.CompanyId != log.CompanyId)
        {
            throw new DailyProgressLogManagementException(
                "The task must belong to the same project and company as the daily log.");
        }

        await EnsureProjectAccessAsync(actor, log.Project, cancellationToken);

        if (!await ProjectDataAccess.IsOperationalSiteAsync(
                _db, log.Project.ConstructionSiteId, cancellationToken))
        {
            throw new DailyProgressLogManagementException(
                "Cannot add daily progress entries or equipment to an inactive, completed, or closed construction site.",
                ManagementErrorType.Conflict);
        }

        if (request.ProgressPercentage < 0m ||
            request.ProgressPercentage > 100m)
        {
            throw new DailyProgressLogManagementException(
                "Progress percentage must be between 0 and 100.",
                ManagementErrorType.Validation);
        }

        if (request.LabourCount < 0)
        {
            throw new DailyProgressLogManagementException(
                "Labour count cannot be negative.",
                ManagementErrorType.Validation);
        }

        if (request.EquipmentHours < 0m)
        {
            throw new DailyProgressLogManagementException(
                "Equipment hours cannot be negative.",
                ManagementErrorType.Validation);
        }

        if (string.IsNullOrWhiteSpace(request.WorkCompleted))
        {
            throw new DailyProgressLogManagementException(
                "Work completed is required.",
                ManagementErrorType.Validation);
        }

        if (task.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled)
        {
            throw new DailyProgressLogManagementException(
                $"A daily progress entry cannot change a {task.Status} task.",
                ManagementErrorType.Conflict);
        }

        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction =
                await _db.Database.BeginTransactionAsync(cancellationToken);

            await _workTaskService.RecordDailyProgressAsync(
                currentUserId,
                task.Id,
                request.ProgressPercentage,
                cancellationToken);

            var entry = new DailyProgressTaskEntry
            {
                CompanyId = log.CompanyId,
                DailyProgressLogId = log.Id,
                WorkTaskId = task.Id,
                ProgressPercentage = request.ProgressPercentage,
                LabourCount = request.LabourCount,
                EquipmentHours = request.EquipmentHours,
                WorkCompleted = request.WorkCompleted.Trim(),
                Remarks = request.Remarks
            };

            _db.DailyProgressTaskEntries.Add(entry);

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new DailyProgressTaskEntryResponse(
                entry.Id,
                task.Id,
                task.TaskNumber,
                task.Title,
                entry.ProgressPercentage,
                entry.LabourCount,
                0,
                entry.EquipmentHours,
                entry.WorkCompleted,
                entry.Remarks);
        });
    }

    public async Task<DailyProgressTaskEntryResponse> CreateWithEquipmentAsync(
        Guid currentUserId,
        CreateDailyProgressTaskEntryWithEquipmentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.TaskEntry is null || request.EquipmentEntries is null)
            throw new DailyProgressLogManagementException(
                "Task entry and equipment entries are required.",
                ManagementErrorType.Validation);

        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_DailyProgress_Create,
            cancellationToken);

        var logQuery = _db.DailyProgressLogs
            .Include(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            logQuery = logQuery.IgnoreQueryFilters();

        var taskRequest = request.TaskEntry;
        var log = await logQuery.FirstOrDefaultAsync(
            x => x.Id == taskRequest.DailyProgressLogId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Daily log not found.", ManagementErrorType.NotFound);

        if (log.Project.CompanyId != log.CompanyId)
            throw new DailyProgressLogManagementException(
                "The daily log has an invalid company relationship.");

        var taskQuery = _db.WorkTasks
            .Include(x => x.Project)
            .Include(x => x.ProjectPhase)
                .ThenInclude(x => x!.Tasks)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            taskQuery = taskQuery.IgnoreQueryFilters();

        var task = await taskQuery.FirstOrDefaultAsync(
            x => x.Id == taskRequest.WorkTaskId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Task not found.", ManagementErrorType.NotFound);

        if (task.CompanyId != log.CompanyId ||
            task.ProjectId != log.ProjectId ||
            task.Project.CompanyId != log.CompanyId)
            throw new DailyProgressLogManagementException(
                "The task must belong to the same project and company as the daily log.");

        await EnsureProjectAccessAsync(actor, log.Project, cancellationToken);

        if (!await ProjectDataAccess.IsOperationalSiteAsync(
                _db, log.Project.ConstructionSiteId, cancellationToken))
        {
            throw new DailyProgressLogManagementException(
                "Cannot add daily progress entries or equipment to an inactive, completed, or closed construction site.",
                ManagementErrorType.Conflict);
        }

        if (taskRequest.ProgressPercentage < 0m ||
            taskRequest.ProgressPercentage > 100m)
            throw new DailyProgressLogManagementException(
                "Progress percentage must be between 0 and 100.",
                ManagementErrorType.Validation);

        if (taskRequest.LabourCount < 0)
            throw new DailyProgressLogManagementException(
                "Labour count cannot be negative.",
                ManagementErrorType.Validation);

        if (string.IsNullOrWhiteSpace(taskRequest.WorkCompleted))
            throw new DailyProgressLogManagementException(
                "Work completed is required.",
                ManagementErrorType.Validation);

        if (task.Status is WorkTaskStatus.Completed or WorkTaskStatus.Cancelled)
            throw new DailyProgressLogManagementException(
                $"A daily progress entry cannot change a {task.Status} task.",
                ManagementErrorType.Conflict);

        decimal totalEquipmentHours = 0m;
        var equipmentEntities = new List<CSM.Domain.Entities.Procurement.Equipment>();

        foreach (var item in request.EquipmentEntries)
        {
            if (item.EquipmentId == Guid.Empty)
                throw new DailyProgressLogManagementException(
                    "A valid procurement equipment item is required.",
                    ManagementErrorType.Validation);

            if (item.HoursUsed < 0m)
                throw new DailyProgressLogManagementException(
                    "Equipment hours cannot be negative.",
                    ManagementErrorType.Validation);

            totalEquipmentHours += item.HoursUsed;

            var equipmentQuery = _db.Equipment.AsQueryable();
            if (IsSuperAdmin(actor))
                equipmentQuery = equipmentQuery.IgnoreQueryFilters();

            var procurementEquipment = await equipmentQuery.FirstOrDefaultAsync(
                x => x.Id == item.EquipmentId &&
                     x.CompanyId == log.CompanyId &&
                     !x.IsDeleted,
                cancellationToken)
                ?? throw new DailyProgressLogManagementException(
                    "The selected procurement equipment was not found in this company.",
                    ManagementErrorType.Validation);

            if (!procurementEquipment.IsActive ||
                procurementEquipment.Status is EquipmentStatus.UnderMaintenance
                    or EquipmentStatus.OutOfService
                    or EquipmentStatus.Retired)
                throw new DailyProgressLogManagementException(
                    "The selected procurement equipment is inactive or unavailable.",
                    ManagementErrorType.Validation);

            var assignmentQuery = _db.EquipmentAssignments.AsQueryable();
            if (IsSuperAdmin(actor))
                assignmentQuery = assignmentQuery.IgnoreQueryFilters();

            var hasValidAssignment = await assignmentQuery.AnyAsync(
                x => x.EquipmentId == procurementEquipment.Id &&
                     x.CompanyId == log.CompanyId &&
                     x.ConstructionSiteId == log.Project.ConstructionSiteId &&
                     x.ReleasedAtUtc == null &&
                     !x.IsDeleted &&
                     (!x.ProjectId.HasValue || x.ProjectId == log.ProjectId),
                cancellationToken);

            if (!hasValidAssignment)
                throw new DailyProgressLogManagementException(
                    "The selected equipment is not actively assigned to this project's construction site.",
                    ManagementErrorType.Validation);

            equipmentEntities.Add(procurementEquipment);
        }

        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction =
                await _db.Database.BeginTransactionAsync(cancellationToken);

            await _workTaskService.RecordDailyProgressAsync(
                currentUserId,
                task.Id,
                taskRequest.ProgressPercentage,
                cancellationToken);

            var entry = new DailyProgressTaskEntry
            {
                CompanyId = log.CompanyId,
                DailyProgressLogId = log.Id,
                WorkTaskId = task.Id,
                ProgressPercentage = taskRequest.ProgressPercentage,
                LabourCount = taskRequest.LabourCount,
                EquipmentHours = totalEquipmentHours,
                WorkCompleted = taskRequest.WorkCompleted.Trim(),
                Remarks = taskRequest.Remarks
            };

            _db.DailyProgressTaskEntries.Add(entry);
            await _db.SaveChangesAsync(cancellationToken);

            for (var i = 0; i < request.EquipmentEntries.Count; i++)
            {
                var item = request.EquipmentEntries[i];
                var equipment = equipmentEntities[i];

                _db.DailyProgressEquipmentEntries.Add(
                    new DailyProgressEquipmentEntry
                    {
                        CompanyId = log.CompanyId,
                        DailyProgressTaskEntryId = entry.Id,
                        EquipmentId = equipment.Id,
                        EquipmentName = equipment.Name,
                        HoursUsed = item.HoursUsed,
                        OperatorName = item.OperatorName,
                        Remarks = item.Remarks
                    });
            }

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new DailyProgressTaskEntryResponse(
                entry.Id,
                task.Id,
                task.TaskNumber,
                task.Title,
                entry.ProgressPercentage,
                entry.LabourCount,
                request.EquipmentEntries.Count,
                entry.EquipmentHours,
                entry.WorkCompleted,
                entry.Remarks);
        });
    }

    public async Task<EquipmentEntryResponse> AddEquipmentAsync(
        Guid currentUserId,
        CreateEquipmentEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Projects_DailyProgress_Create, cancellationToken);

        var query = _db.DailyProgressTaskEntries
            .Include(x => x.DailyProgressLog)
                .ThenInclude(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        var taskEntry = await query.SingleOrDefaultAsync(
            x => x.Id == request.DailyProgressTaskEntryId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Task entry not found.", ManagementErrorType.NotFound);

        if (taskEntry.CompanyId != taskEntry.DailyProgressLog.CompanyId)
            throw new DailyProgressLogManagementException(
                "The task entry has an invalid company relationship.");

        await EnsureProjectAccessAsync(
            actor, taskEntry.DailyProgressLog.Project, cancellationToken);

        if (!await ProjectDataAccess.IsOperationalSiteAsync(
                _db, taskEntry.DailyProgressLog.Project.ConstructionSiteId,
                cancellationToken))
        {
            throw new DailyProgressLogManagementException(
                "Cannot add equipment to an inactive, completed, or closed construction site.",
                ManagementErrorType.Conflict);
        }

        if (request.EquipmentId == Guid.Empty)
            throw new DailyProgressLogManagementException(
                "A valid procurement equipment item is required.",
                ManagementErrorType.Validation);

        if (request.HoursUsed < 0m)
            throw new DailyProgressLogManagementException(
                "Equipment hours cannot be negative.",
                ManagementErrorType.Validation);

        var equipmentQuery = _db.Equipment.AsQueryable();

        if (IsSuperAdmin(actor))
            equipmentQuery = equipmentQuery.IgnoreQueryFilters();

        var procurementEquipment = await equipmentQuery.FirstOrDefaultAsync(
            x => x.Id == request.EquipmentId &&
                 x.CompanyId == taskEntry.CompanyId &&
                 !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "The selected procurement equipment was not found in this company.",
                ManagementErrorType.Validation);

        if (!procurementEquipment.IsActive ||
            procurementEquipment.Status is EquipmentStatus.UnderMaintenance
                or EquipmentStatus.OutOfService
                or EquipmentStatus.Retired)
        {
            throw new DailyProgressLogManagementException(
                "The selected procurement equipment is inactive or unavailable.",
                ManagementErrorType.Validation);
        }

        var equipment = new DailyProgressEquipmentEntry
        {
            CompanyId = taskEntry.CompanyId,
            DailyProgressTaskEntryId = taskEntry.Id,
            EquipmentId = procurementEquipment.Id,
            EquipmentName = procurementEquipment.Name,
            HoursUsed = request.HoursUsed,
            OperatorName = request.OperatorName,
            Remarks = request.Remarks
        };

        _db.DailyProgressEquipmentEntries.Add(equipment);

        taskEntry.EquipmentHours += request.HoursUsed;

        await _db.SaveChangesAsync(cancellationToken);

        return new EquipmentEntryResponse(
            equipment.Id,
            equipment.EquipmentId,
            equipment.EquipmentName,
            equipment.HoursUsed,
            equipment.OperatorName,
            equipment.Remarks);
    }

    public async Task<IReadOnlyCollection<DailyProgressTaskEntryResponse>> GetByLogAsync(
        Guid currentUserId,
        Guid dailyProgressLogId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Projects_View, cancellationToken);

        var query = _db.DailyProgressLogs
            .Include(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        var log = await query.SingleOrDefaultAsync(
            x => x.Id == dailyProgressLogId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Daily log not found.", ManagementErrorType.NotFound);

        if (log.Project.CompanyId != log.CompanyId)
            throw new DailyProgressLogManagementException(
                "The daily log has an invalid company relationship.");

        await EnsureProjectAccessAsync(actor, log.Project, cancellationToken);

        var entriesQuery = _db.DailyProgressTaskEntries
            .Where(x =>
                x.DailyProgressLogId == dailyProgressLogId &&
                x.CompanyId == log.CompanyId &&
                !x.IsDeleted);

        if (IsSuperAdmin(actor))
            entriesQuery = entriesQuery.IgnoreQueryFilters();

        return await entriesQuery
            .Include(x => x.WorkTask)
            .Include(x => x.EquipmentEntries)
            .Select(x => new DailyProgressTaskEntryResponse(
                x.Id,
                x.WorkTaskId,
                x.WorkTask.TaskNumber,
                x.WorkTask.Title,
                x.ProgressPercentage,
                x.LabourCount,
                x.EquipmentEntries.Count,
                x.EquipmentHours,
                x.WorkCompleted,
                x.Remarks))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EquipmentEntryResponse>> GetEquipmentAsync(
        Guid currentUserId,
        Guid taskEntryId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(
            currentUserId, GranularPermission.Projects_View, cancellationToken);

        var query = _db.DailyProgressTaskEntries
            .Include(x => x.DailyProgressLog)
                .ThenInclude(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();

        var taskEntry = await query.SingleOrDefaultAsync(
            x => x.Id == taskEntryId && !x.IsDeleted,
            cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Task entry not found.", ManagementErrorType.NotFound);

        if (taskEntry.CompanyId != taskEntry.DailyProgressLog.CompanyId)
            throw new DailyProgressLogManagementException(
                "The task entry has an invalid company relationship.");

        await EnsureProjectAccessAsync(
            actor, taskEntry.DailyProgressLog.Project, cancellationToken);

        var equipmentQuery = _db.DailyProgressEquipmentEntries
            .Where(x =>
                x.DailyProgressTaskEntryId == taskEntryId &&
                x.CompanyId == taskEntry.CompanyId &&
                !x.IsDeleted);

        if (IsSuperAdmin(actor))
            equipmentQuery = equipmentQuery.IgnoreQueryFilters();

        return await equipmentQuery
            .Select(x => new EquipmentEntryResponse(
                x.Id,
                x.EquipmentId,
                x.EquipmentName,
                x.HoursUsed,
                x.OperatorName,
                x.Remarks))
            .ToListAsync(cancellationToken);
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
                x => x.Id == userId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Current user was not found or is inactive.");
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
            throw new DailyProgressLogManagementException(
                "You do not have permission to perform this daily progress task entry operation.",
                ManagementErrorType.Forbidden);
        }
    }

    private async Task EnsureProjectAccessAsync(
        User actor,
        Project project,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
            return;

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != project.CompanyId)
        {
            throw new DailyProgressLogManagementException(
                "You cannot access this project outside your company.",
                ManagementErrorType.Forbidden);
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
            _db,
            actor,
            project.CompanyId,
            project.ConstructionSiteId,
            cancellationToken))
        {
            throw new DailyProgressLogManagementException(
                "You are not assigned to this project's site.",
                ManagementErrorType.Forbidden);
        }
    }

    private static bool IsSuperAdmin(User actor)
    {
        return actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            string.Equals(
                userRole.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));
    }
}
