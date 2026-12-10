using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.Progress;
using CSM.Application.Projects.Progress.Dtos;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ProjectProgressService : IProjectProgressService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ProjectProgressService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<ProjectProgressResponse?> GetByProjectAsync(
        Guid projectId,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsureProjectViewPermissionAsync(
            currentUserId,
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        var access = await ProjectDataAccess.GetProjectAccessAsync(
            _context,
            scope,
            projectId,
            cancellationToken);

        var project = await _context.Projects
            .AsNoTracking()
            .Where(x =>
                x.Id == projectId &&
                !x.IsDeleted &&
                (scope.IsSuperAdmin ||
                 x.CompanyId == access.CompanyId))
            .Select(x => new
            {
                x.Id,
                x.Name
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (project is null)
            return null;

        var tasks = await GetProjectTasksAsync(
            projectId,
            access.CompanyId,
            scope.IsSuperAdmin,
            cancellationToken);

        var totalTasks = tasks.Count;

        var completed = tasks.Count(
            x => x.Status == WorkTaskStatus.Completed);

        var inProgress = tasks.Count(
            x => x.Status == WorkTaskStatus.InProgress);

        var notStarted = tasks.Count(
            x => x.Status == WorkTaskStatus.NotStarted);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var overdue = tasks.Count(x =>
            x.Status != WorkTaskStatus.Completed &&
            x.PlannedEndDate.HasValue &&
            x.PlannedEndDate.Value < today);

        var overallProgress = CalculateActualProgress(tasks);

        string health;

        if (totalTasks == 0)
        {
            health = "NotStarted";
        }
        else if (overdue > 0)
        {
            health = "Delayed";
        }
        else if (overallProgress >= 75m)
        {
            health = "OnSchedule";
        }
        else
        {
            health = "AtRisk";
        }

        return new ProjectProgressResponse
        {
            ProjectId = project.Id,
            ProjectName = project.Name,
            TotalTasks = totalTasks,
            CompletedTasks = completed,
            InProgressTasks = inProgress,
            NotStartedTasks = notStarted,
            OverdueTasks = overdue,
            OverallProgress = overallProgress,
            EstimatedHours = 0m,
            ActualHours = 0m,
            HealthStatus = health
        };
    }

    public async Task<ProjectProgressDashboardResponse> GetDashboardAsync(
        Guid currentUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        await EnsureProjectViewPermissionAsync(
            currentUserId,
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        var access = await ProjectDataAccess.GetProjectAccessAsync(
            _context,
            scope,
            projectId,
            cancellationToken);

        var project = await _context.Projects
            .AsNoTracking()
            .Where(x =>
                x.Id == projectId &&
                !x.IsDeleted &&
                (scope.IsSuperAdmin ||
                 x.CompanyId == access.CompanyId))
            .Select(x => new
            {
                x.Id,
                x.Name
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Project not found.");

        var tasks = await GetProjectTasksAsync(
            projectId,
            access.CompanyId,
            scope.IsSuperAdmin,
            cancellationToken);

        var totalTasks = tasks.Count;

        var completedTasks = tasks.Count(
            x => x.Status == WorkTaskStatus.Completed);

        var remainingTasks = totalTasks - completedTasks;

        var actualProgress = CalculateActualProgress(tasks);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var plannedProgress = CalculatePlannedProgress(
            tasks,
            today);

        var delaysQuery = _context.ProjectDelays
            .AsNoTracking()
            .Where(x =>
                x.ProjectId == projectId &&
                !x.IsDeleted &&
                (scope.IsSuperAdmin ||
                 x.CompanyId == access.CompanyId));

        var openDelays = await delaysQuery
            .CountAsync(
                x => !x.IsResolved,
                cancellationToken);

        var totalDelayDays = await delaysQuery
            .SumAsync(
                x => (int?)x.DelayDays,
                cancellationToken) ?? 0;

        return new ProjectProgressDashboardResponse(
            project.Id,
            project.Name,
            plannedProgress,
            actualProgress,
            totalTasks,
            completedTasks,
            remainingTasks,
            openDelays,
            totalDelayDays);
    }

    private async Task EnsureProjectViewPermissionAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                userId,
                GranularPermission.Projects_View.ToString(),
                cancellationToken))
        {
            throw new ProjectManagementException(
                "You are not authorized to view project progress.",
                ManagementErrorType.Forbidden);
        }
    }

    private async Task<List<CSM.Domain.Entities.Projects.WorkTask>>
        GetProjectTasksAsync(
            Guid projectId,
            Guid companyId,
            bool isSuperAdmin,
            CancellationToken cancellationToken)
    {
        var query = _context.WorkTasks
            .AsNoTracking()
            .Where(x =>
                x.ProjectId == projectId &&
                x.Status != WorkTaskStatus.Cancelled);

        if (!isSuperAdmin)
        {
            query = query.Where(
                x => x.CompanyId == companyId);
        }

        return await query.ToListAsync(cancellationToken);
    }

    private static decimal CalculateActualProgress(
        IReadOnlyCollection<CSM.Domain.Entities.Projects.WorkTask> tasks)
    {
        if (tasks.Count == 0)
            return 0m;

        return Math.Round(
            tasks.Average(x => x.ProgressPercentage),
            2);
    }

    private static decimal CalculatePlannedProgress(
        IReadOnlyCollection<CSM.Domain.Entities.Projects.WorkTask> tasks,
        DateOnly today)
    {
        var scheduledTasks = tasks
            .Where(x =>
                x.PlannedStartDate.HasValue &&
                x.PlannedEndDate.HasValue &&
                x.PlannedEndDate.Value >= x.PlannedStartDate.Value)
            .ToList();

        if (scheduledTasks.Count == 0)
            return 0m;

        var totalPlannedProgress = scheduledTasks.Sum(task =>
        {
            var start = task.PlannedStartDate!.Value;
            var end = task.PlannedEndDate!.Value;

            if (today < start)
                return 0m;

            if (today >= end)
                return 100m;

            var totalDays =
                end.DayNumber - start.DayNumber + 1;

            var elapsedDays =
                today.DayNumber - start.DayNumber + 1;

            return (decimal)elapsedDays / totalDays * 100m;
        });

        return Math.Round(
            totalPlannedProgress / scheduledTasks.Count,
            2);
    }
}
