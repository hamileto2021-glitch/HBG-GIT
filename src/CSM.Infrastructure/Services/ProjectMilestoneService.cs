using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.ProjectMilestones;
using CSM.Application.Projects.ProjectMilestones.Dtos;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace CSM.Infrastructure.Services;

public sealed class ProjectMilestoneService : IProjectMilestoneService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ProjectMilestoneService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<ProjectMilestoneResponse>> GetAllAsync(
        Guid currentUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view project milestones.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);
        await ProjectDataAccess.EnsureProjectAccessAsync(
            _context,
            scope,
            projectId,
            cancellationToken);

        return await _context.Milestones
            .AsNoTracking()
            .Where(x =>
                x.ProjectId == projectId &&
                (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId))
            .OrderBy(x => x.PlannedDate)
            .Select(MapToResponse)
            .ToListAsync(cancellationToken);
    }

    public async Task<ProjectMilestoneResponse?> GetByIdAsync(
        Guid currentUserId,
        Guid milestoneId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view project milestones.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        return await _context.Milestones
            .AsNoTracking()
            .Where(x =>
                x.Id == milestoneId &&
                (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                (scope.CanAccessAllSites ||
                 scope.AccessibleSiteIds.Contains(
                     x.Project.ConstructionSiteId)))
            .Select(MapToResponse)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ProjectMilestoneResponse> CreateAsync(
        Guid currentUserId,
        CreateProjectMilestoneRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to manage project milestones.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);
        await ProjectDataAccess.GetProjectAccessAsync(
            _context,
            scope,
            request.ProjectId,
            cancellationToken,
            requireOperationalSite: true);

        var project = await _context.Projects
            .FirstOrDefaultAsync(
                x => x.Id == request.ProjectId &&
                     (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId),
                cancellationToken);

        if (project is null)
            throw new Exception("Project not found.");

        if (string.IsNullOrWhiteSpace(request.MilestoneNumber))
            throw new InvalidOperationException("Milestone number is required.");

        var milestoneNumber = request.MilestoneNumber.Trim();
        Milestone milestone = null!;

        var executionStrategy =
            _context.Database.CreateExecutionStrategy();

        await executionStrategy.ExecuteAsync(
            async () =>
            {
                await using var transaction =
                    await _context.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({project.CompanyId.ToString()}, 0))",
                    cancellationToken);

                var exists = await _context.Milestones
                    .IgnoreQueryFilters()
                    .AnyAsync(
                        x => x.CompanyId == project.CompanyId &&
                             x.ProjectId == request.ProjectId &&
                             x.MilestoneNumber == milestoneNumber,
                        cancellationToken);

                if (exists)
                {
                    throw new InvalidOperationException(
                        "A milestone with this milestone number already exists.");
                }

                milestone = new Milestone
                {
                    CompanyId = project.CompanyId,
                    ProjectId = request.ProjectId,
                    MilestoneNumber = milestoneNumber,
                    Name = request.Name.Trim(),
                    Description = request.Description,
                    PlannedDate = request.PlannedDate,
                    ActualDate = request.ActualDate,
                    Status = request.Status,
                    ProgressPercentage = request.ProgressPercentage,
                    Notes = request.Notes
                };

                _context.Milestones.Add(milestone);
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });

        return MapToResponse.Compile()(milestone);
    }
    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        string message,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                permission.ToString(),
                cancellationToken))
        {
            throw new ProjectManagementException(
                message,
                ManagementErrorType.Forbidden);
        }
    }

private static readonly Expression<Func<Milestone, ProjectMilestoneResponse>>
    MapToResponse = m => new ProjectMilestoneResponse
    {
        Id = m.Id,
        CompanyId = m.CompanyId,
        ProjectId = m.ProjectId,
        ProjectPhaseId = m.ProjectPhaseId,
        PhaseName = m.ProjectPhase != null ? m.ProjectPhase.Name : null,
        MilestoneNumber = m.MilestoneNumber,
        Name = m.Name,
        Description = m.Description,
        PlannedDate = m.PlannedDate,
        ActualDate = m.ActualDate,
        Status = m.Status,
        ProgressPercentage = m.ProgressPercentage,
        Notes = m.Notes
    };
}