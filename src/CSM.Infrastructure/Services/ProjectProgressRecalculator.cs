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
        var milestones = await dbContext.Milestones
            .Where(x =>
                x.CompanyId == companyId &&
                x.ProjectId == projectId)
            .ToListAsync(cancellationToken);

        foreach (var milestone in milestones)
        {
            var linkedTasks = await dbContext.WorkTasks
                .Where(x =>
                    x.ProjectId == projectId &&
                    x.CompanyId == companyId &&
                    x.MilestoneId == milestone.Id)
                .Select(x => new
                {
                    x.ProgressPercentage,
                    x.Status,
                    x.ActualEndDate
                })
                .ToListAsync(cancellationToken);

            // Preserve manually managed milestones with no linked tasks.
            if (linkedTasks.Count == 0)
            {
                continue;
            }

            var tasks = linkedTasks
                .Where(x => x.Status != WorkTaskStatus.Cancelled)
                .ToList();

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
                milestone.ActualDate = tasks
                    .Where(x => x.ActualEndDate.HasValue)
                    .Max(x => x.ActualEndDate);
            }
            else
            {
                milestone.Status = MilestoneStatus.InProgress;
                milestone.ActualDate = null;
            }
        }

        var phasesQuery = dbContext.ProjectPhases
            .Where(x =>
                x.ProjectId == projectId &&
                x.CompanyId == companyId);

        if (phaseId.HasValue)
        {
            phasesQuery = phasesQuery.Where(
                x => x.Id == phaseId.Value);
        }

        var phases = await phasesQuery.ToListAsync(cancellationToken);

        foreach (var phase in phases)
        {
            var linkedTasks = await dbContext.WorkTasks
                .Where(x =>
                    x.ProjectId == projectId &&
                    x.CompanyId == companyId &&
                    x.ProjectPhaseId == phase.Id)
                .Select(x => new
                {
                    x.ProgressPercentage,
                    x.Status,
                    x.ActualStartDate,
                    x.ActualEndDate
                })
                .ToListAsync(cancellationToken);

            // Preserve manually managed phases with no linked tasks.
            if (linkedTasks.Count == 0)
            {
                continue;
            }

            var tasks = linkedTasks
                .Where(x => x.Status != WorkTaskStatus.Cancelled)
                .ToList();

            if (tasks.Count == 0)
            {
                phase.ProgressPercentage = 0m;
                phase.Status = ProjectPhaseStatus.Cancelled;
                phase.ActualStartDate = null;
                phase.ActualEndDate = null;
                continue;
            }

            phase.ProgressPercentage = Math.Round(
                tasks.Average(x => x.ProgressPercentage),
                2);

            if (phase.Status is
                ProjectPhaseStatus.OnHold or
                ProjectPhaseStatus.Cancelled)
            {
                continue;
            }

            if (tasks.All(x =>
                x.Status == WorkTaskStatus.Completed))
            {
                phase.ProgressPercentage = 100m;
                phase.Status = ProjectPhaseStatus.Completed;
                phase.ActualStartDate = tasks
                    .Where(x => x.ActualStartDate.HasValue)
                    .Min(x => x.ActualStartDate);
                phase.ActualEndDate = tasks
                    .Where(x => x.ActualEndDate.HasValue)
                    .Max(x => x.ActualEndDate);
            }
            else
            {
                phase.Status = tasks.Any(x =>
                    x.Status is WorkTaskStatus.InProgress
                        or WorkTaskStatus.Blocked
                        or WorkTaskStatus.OnHold)
                    ? ProjectPhaseStatus.InProgress
                    : ProjectPhaseStatus.NotStarted;

                phase.ActualStartDate = tasks
                    .Where(x => x.ActualStartDate.HasValue)
                    .Min(x => x.ActualStartDate);
                phase.ActualEndDate = null;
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
