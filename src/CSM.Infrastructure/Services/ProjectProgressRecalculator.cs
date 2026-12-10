using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ProjectProgressRecalculator(
    ApplicationDbContext dbContext)
{
    public async Task RecalculateAsync(
        Guid projectId,
        Guid companyId,
        Guid? phaseId,
        CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var milestones = await dbContext.Milestones
            .Where(x =>
                x.CompanyId == companyId &&
                x.ProjectId == projectId)
            .ToListAsync(cancellationToken);

        foreach (var milestone in milestones)
        {
            var tasks = await dbContext.WorkTasks
                .Where(x =>
                    x.ProjectId == projectId &&
                    x.CompanyId == companyId &&
                    x.MilestoneId == milestone.Id &&
                    x.Status != WorkTaskStatus.Cancelled)
                .Select(x => new
                {
                    x.ProgressPercentage,
                    x.Status
                })
                .ToListAsync(cancellationToken);

            if (tasks.Count == 0)
            {
                milestone.ProgressPercentage = 0m;

                if (milestone.Status != MilestoneStatus.Delayed)
                {
                    milestone.Status = MilestoneStatus.Pending;
                    milestone.ActualDate = null;
                }

                continue;
            }

            var allCompleted = tasks.All(
                x => x.Status == WorkTaskStatus.Completed);

            milestone.ProgressPercentage = allCompleted
                ? 100m
                : Math.Round(
                    tasks.Average(x => x.ProgressPercentage),
                    2);

            if (milestone.Status == MilestoneStatus.Delayed &&
                !allCompleted)
            {
                continue;
            }

            if (allCompleted)
            {
                milestone.Status = MilestoneStatus.Completed;
                milestone.ActualDate ??= today;
            }
            else
            {
                milestone.Status = MilestoneStatus.InProgress;
                milestone.ActualDate = null;
            }
        }

        if (phaseId.HasValue)
        {
            var phase = await dbContext.ProjectPhases
                .SingleOrDefaultAsync(
                    x =>
                        x.Id == phaseId.Value &&
                        x.ProjectId == projectId &&
                        x.CompanyId == companyId,
                    cancellationToken);

            if (phase is not null)
            {
                var tasks = await dbContext.WorkTasks
                    .Where(x =>
                        x.ProjectId == projectId &&
                        x.CompanyId == companyId &&
                        x.ProjectPhaseId == phase.Id &&
                        x.Status != WorkTaskStatus.Cancelled)
                    .Select(x => new
                    {
                        x.ProgressPercentage,
                        x.Status
                    })
                    .ToListAsync(cancellationToken);

                phase.ProgressPercentage = tasks.Count == 0
                    ? 0m
                    : Math.Round(
                        tasks.Average(x => x.ProgressPercentage),
                        2);

                if (phase.Status is not
                    (ProjectPhaseStatus.OnHold or
                     ProjectPhaseStatus.Cancelled))
                {
                    if (tasks.Count > 0 &&
                        tasks.All(x =>
                            x.Status == WorkTaskStatus.Completed))
                    {
                        phase.ProgressPercentage = 100m;
                        phase.Status = ProjectPhaseStatus.Completed;
                        phase.ActualStartDate ??= today;
                        phase.ActualEndDate ??= today;
                    }
                    else
                    {
                        phase.Status = tasks.Any(x =>
                            x.Status is WorkTaskStatus.InProgress
                                or WorkTaskStatus.Blocked
                                or WorkTaskStatus.OnHold)
                            ? ProjectPhaseStatus.InProgress
                            : ProjectPhaseStatus.NotStarted;

                        phase.ActualEndDate = null;
                    }
                }
            }
        }

        var project = await dbContext.Projects
            .SingleOrDefaultAsync(
                x =>
                    x.Id == projectId &&
                    x.CompanyId == companyId,
                cancellationToken);

        if (project is not null)
        {
            var progress = await dbContext.WorkTasks
                .Where(x =>
                    x.ProjectId == projectId &&
                    x.CompanyId == companyId &&
                    x.Status != WorkTaskStatus.Cancelled)
                .Select(x => (decimal?)x.ProgressPercentage)
                .AverageAsync(cancellationToken);

            project.ProgressPercentage = Math.Round(
                progress ?? 0m,
                2);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
