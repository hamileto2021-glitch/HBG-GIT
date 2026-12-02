using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.DailyProgressTaskEntries;
using CSM.Application.Projects.DailyProgressTaskEntries.Dtos;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Constants;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public class DailyProgressTaskEntryService : IDailyProgressTaskEntryService
{
    private readonly ApplicationDbContext _db;

    public DailyProgressTaskEntryService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<DailyProgressTaskEntryResponse> CreateAsync(
        Guid currentUserId,
        CreateDailyProgressTaskEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        var log = await _db.DailyProgressLogs
            .Include(x => x.Project)
            .FirstOrDefaultAsync(
                x => x.Id == request.DailyProgressLogId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException("Daily log not found.", ManagementErrorType.NotFound);

        var task = await _db.WorkTasks
            .Include(x => x.Project)
            .Include(x => x.ProjectPhase)
                .ThenInclude(x => x!.Tasks)
            .FirstOrDefaultAsync(
                x => x.Id == request.WorkTaskId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException("Task not found.", ManagementErrorType.NotFound);

        if (task.CompanyId != log.CompanyId ||
            task.ProjectId != log.ProjectId)
        {
            throw new DailyProgressLogManagementException(
                "The task must belong to the same project and company as the daily log.");
        }

        await EnsureProjectAccessAsync(actor, log.Project, cancellationToken);

        var entry = new DailyProgressTaskEntry
        {
            CompanyId = log.CompanyId,
            DailyProgressLogId = log.Id,
            WorkTaskId = task.Id,
            ProgressPercentage = request.ProgressPercentage,
            LabourCount = request.LabourCount,
            EquipmentHours = request.EquipmentHours,
            WorkCompleted = request.WorkCompleted,
            Remarks = request.Remarks
        };

        _db.DailyProgressTaskEntries.Add(entry);

        // Update task
        task.ProgressPercentage = request.ProgressPercentage;
        task.Status = request.ProgressPercentage switch
        {
            0 => WorkTaskStatus.NotStarted,
            100 => WorkTaskStatus.Completed,
            _ => WorkTaskStatus.InProgress
        };

        // Update phase
        var phase = task.ProjectPhase;

        if (phase is not null)
        {
            phase.ProgressPercentage = phase.Tasks.Any()
                ? phase.Tasks.Average(x => x.ProgressPercentage)
                : 0;

            phase.Status = phase.ProgressPercentage switch
            {
                0 => ProjectPhaseStatus.NotStarted,
                100 => ProjectPhaseStatus.Completed,
                _ => ProjectPhaseStatus.InProgress
            };
        }

        await _db.SaveChangesAsync(cancellationToken);

        return new DailyProgressTaskEntryResponse(
            entry.Id,
            task.Id,
            task.TaskNumber,
            task.Title,
            entry.ProgressPercentage,
            entry.LabourCount,
            0,                          // EquipmentCount
            entry.EquipmentHours,
            entry.WorkCompleted,
            entry.Remarks);
    }

    public async Task<EquipmentEntryResponse> AddEquipmentAsync(
        Guid currentUserId,
        CreateEquipmentEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        var taskEntry = await _db.DailyProgressTaskEntries
            .Include(x => x.DailyProgressLog)
                .ThenInclude(x => x.Project)
            .SingleOrDefaultAsync(
                x => x.Id == request.DailyProgressTaskEntryId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException("Task entry not found.", ManagementErrorType.NotFound);

        await EnsureProjectAccessAsync(
            actor,
            taskEntry.DailyProgressLog.Project,
            cancellationToken);

        var equipment = new DailyProgressEquipmentEntry
        {
            CompanyId = taskEntry.CompanyId,
            DailyProgressTaskEntryId = taskEntry.Id,
            EquipmentId = request.EquipmentId,
            EquipmentName = request.EquipmentName,
            HoursUsed = request.HoursUsed,
            OperatorName = request.OperatorName,
            Remarks = request.Remarks
        };

        _db.DailyProgressEquipmentEntries.Add(equipment);

        // Update total equipment hours on the task entry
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

        var log = await _db.DailyProgressLogs
            .Include(x => x.Project)
            .SingleOrDefaultAsync(
                x => x.Id == dailyProgressLogId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException("Daily log not found.", ManagementErrorType.NotFound);

        await EnsureProjectAccessAsync(actor, log.Project, cancellationToken);

        return await _db.DailyProgressTaskEntries
            .Where(x => x.DailyProgressLogId == dailyProgressLogId && !x.IsDeleted)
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

        var taskEntry = await _db.DailyProgressTaskEntries
            .Include(x => x.DailyProgressLog)
                .ThenInclude(x => x.Project)
            .SingleOrDefaultAsync(
                x => x.Id == taskEntryId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException("Task entry not found.", ManagementErrorType.NotFound);

        await EnsureProjectAccessAsync(
            actor,
            taskEntry.DailyProgressLog.Project,
            cancellationToken);

        return await _db.DailyProgressEquipmentEntries
            .Where(x => x.DailyProgressTaskEntryId == taskEntryId && !x.IsDeleted)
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
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new DailyProgressLogManagementException(
                "Current user was not found or is inactive.");
    }

    private async Task EnsureProjectAccessAsync(
        User actor,
        Project project,
        CancellationToken cancellationToken)
    {
        var isSuperAdmin = actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            string.Equals(
                userRole.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

        if (isSuperAdmin)
        {
            return;
        }

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != project.CompanyId)
        {
            throw new DailyProgressLogManagementException(
                "You cannot access this project outside your company.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _db,
                actor,
                project.CompanyId,
                project.ConstructionSiteId,
                cancellationToken))
        {
            throw new DailyProgressLogManagementException(
                "You are not assigned to this project's site.");
        }
    }
}