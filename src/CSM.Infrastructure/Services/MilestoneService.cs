using CSM.Application.Common.Exceptions;
using CSM.Infrastructure.Security;
using CSM.Application.Projects.Milestones;
using CSM.Application.Projects.Milestones.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class MilestoneService : IMilestoneService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public MilestoneService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<MilestoneResponse>> GetAllAsync(
        Guid currentUserId,
        Guid projectId,
        Guid? projectPhaseId = null,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Projects_View.ToString(),
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You do not have permission to view milestones.",
                ManagementErrorType.Forbidden);
        }
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var project = await GetProjectAsync(
            projectId,
            cancellationToken);

        await EnsureProjectAccessAsync(actor, project, cancellationToken);

        if (projectPhaseId.HasValue)
        {
            await ValidatePhaseAsync(
                project.Id,
                projectPhaseId.Value,
                cancellationToken);
        }

        IQueryable<Milestone> query =
            _dbContext.Milestones
                .AsNoTracking()
                .Where(x => x.ProjectId == project.Id);

        if (projectPhaseId.HasValue)
        {
            query = query.Where(
                x => x.ProjectPhaseId == projectPhaseId.Value);
        }

        var milestones = await query
            .OrderBy(x => x.PlannedDate)
            .ThenBy(x => x.Name)
            .ToListAsync(cancellationToken);

        return milestones
            .Select(Map)
            .ToArray();
    }

    public async Task<MilestoneResponse> GetByIdAsync(
        Guid currentUserId,
        Guid milestoneId,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Projects_View.ToString(),
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You do not have permission to view milestones.",
                ManagementErrorType.Forbidden);
        }
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var milestone = await GetMilestoneAsync(
            milestoneId,
            cancellationToken);

        await EnsureMilestoneAccessAsync(actor, milestone, cancellationToken);

        return Map(milestone);
    }

    public async Task<MilestoneResponse> CreateAsync(
        Guid currentUserId,
        CreateMilestoneRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Projects_Manage.ToString(),
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You do not have permission to manage milestones.",
                ManagementErrorType.Forbidden);
        }
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        ValidateName(request.Name);

        var project = await GetProjectAsync(
            request.ProjectId,
            cancellationToken);

        await EnsureProjectAccessAsync(actor, project, cancellationToken);

        if (!await ProjectDataAccess.IsOperationalSiteAsync(
                _dbContext, project.ConstructionSiteId, cancellationToken))
        {
            throw new MilestoneManagementException(
                "Cannot create milestones for an inactive, completed, or closed construction site.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        EnsureProjectCanBeModified(project);

        if (request.ProjectPhaseId.HasValue)
        {
            await ValidatePhaseAsync(
                project.Id,
                request.ProjectPhaseId.Value,
                cancellationToken);
        }

        Milestone milestone = null!;

        var executionStrategy =
            _dbContext.Database.CreateExecutionStrategy();

        await executionStrategy.ExecuteAsync(
            async () =>
            {
                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.ReadCommitted,
                        cancellationToken);

                await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({project.CompanyId.ToString()}, 0))",
                    cancellationToken);

                var milestoneNumber =
                    await GetNextMilestoneNumberAsync(
                        project.CompanyId,
                        cancellationToken);

                milestone = new Milestone
                {
                    CompanyId = project.CompanyId,
                    MilestoneNumber = milestoneNumber,
                    ProjectId = project.Id,
                    ProjectPhaseId = request.ProjectPhaseId,
                    Name = request.Name.Trim(),
                    Description = Clean(request.Description),
                    PlannedDate = request.PlannedDate,
                    ActualDate = null,
                    Status = MilestoneStatus.Pending
                };

                _dbContext.Milestones.Add(milestone);

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });

        return Map(milestone);
    }

    public async Task<MilestoneResponse> UpdateAsync(
        Guid currentUserId,
        Guid milestoneId,
        UpdateMilestoneRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Projects_Manage.ToString(),
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You do not have permission to manage milestones.",
                ManagementErrorType.Forbidden);
        }
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        ValidateName(request.Name);

        var milestone = await GetMilestoneAsync(
            milestoneId,
            cancellationToken);

        await EnsureMilestoneAccessAsync(actor, milestone, cancellationToken);

        var project = await GetProjectAsync(
            milestone.ProjectId,
            cancellationToken);

        EnsureProjectCanBeModified(project);

        if (milestone.Status == MilestoneStatus.Completed)
        {
            throw new MilestoneManagementException(
                "A completed milestone cannot be edited. Reopen it first.");
        }

        if (request.ProjectPhaseId.HasValue)
        {
            await ValidatePhaseAsync(
                project.Id,
                request.ProjectPhaseId.Value,
                cancellationToken);
        }

        milestone.ProjectPhaseId =
            request.ProjectPhaseId;

        milestone.Name =
            request.Name.Trim();

        milestone.Description =
            Clean(request.Description);

        milestone.PlannedDate =
            request.PlannedDate;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(milestone);
    }

    public async Task<MilestoneResponse> CompleteAsync(
        Guid currentUserId,
        Guid milestoneId,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Projects_Manage.ToString(),
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You do not have permission to manage milestones.",
                ManagementErrorType.Forbidden);
        }
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);


        var milestone = await GetMilestoneAsync(
            milestoneId,
            cancellationToken);

        await EnsureMilestoneAccessAsync(actor, milestone, cancellationToken);

        var project = await GetProjectAsync(
            milestone.ProjectId,
            cancellationToken);

        EnsureProjectCanBeModified(project);

        if (milestone.Status == MilestoneStatus.Completed)
        {
            return Map(milestone);
        }

        var linkedTaskStatuses = await _dbContext.WorkTasks
            .Where(x =>
                x.ProjectId == milestone.ProjectId &&
                x.CompanyId == milestone.CompanyId &&
                x.MilestoneId == milestone.Id)
            .Select(x => x.Status)
            .ToListAsync(cancellationToken);

        if (linkedTaskStatuses.Count > 0 &&
            linkedTaskStatuses.Any(
                status => status != WorkTaskStatus.Completed))
        {
            throw new MilestoneManagementException(
                "A milestone with linked tasks can only be completed when every linked task is completed.",
                ManagementErrorType.Conflict);
        }

        milestone.Status = MilestoneStatus.Completed;
        milestone.ActualDate = DateOnly.FromDateTime(DateTime.UtcNow);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(milestone);
    }

    public async Task<MilestoneResponse> ReopenAsync(
        Guid currentUserId,
        Guid milestoneId,
        CancellationToken cancellationToken = default)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                GranularPermission.Projects_Manage.ToString(),
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You do not have permission to manage milestones.",
                ManagementErrorType.Forbidden);
        }
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);


        var milestone = await GetMilestoneAsync(
            milestoneId,
            cancellationToken);

        await EnsureMilestoneAccessAsync(actor, milestone, cancellationToken);

        var project = await GetProjectAsync(
            milestone.ProjectId,
            cancellationToken);

        EnsureProjectCanBeModified(project);

        if (milestone.Status != MilestoneStatus.Completed)
        {
            return Map(milestone);
        }

        milestone.Status = MilestoneStatus.Pending;
        milestone.ActualDate = null;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(milestone);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId && x.IsActive && !x.IsDeleted,
                cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new MilestoneManagementException(
                "Current user was not found or is inactive.");
        }

        return user;
    }

    private async Task<Project> GetProjectAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Projects
            .SingleOrDefaultAsync(
                x => x.Id == projectId,
                cancellationToken)
            ?? throw new MilestoneManagementException(
                "Project was not found.");
    }

    private async Task<Milestone> GetMilestoneAsync(
        Guid milestoneId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Milestones
            .SingleOrDefaultAsync(
                x => x.Id == milestoneId,
                cancellationToken)
            ?? throw new MilestoneManagementException(
                "Milestone was not found.");
    }

    private async Task ValidatePhaseAsync(
        Guid projectId,
        Guid phaseId,
        CancellationToken cancellationToken)
    {
        var phase = await _dbContext.ProjectPhases
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == phaseId,
                cancellationToken);

        if (phase is null)
        {
            throw new MilestoneManagementException(
                "Project phase was not found.");
        }

        if (phase.ProjectId != projectId)
        {
            throw new MilestoneManagementException(
                "The selected project phase does not belong to this project.");
        }
    }

    private async Task EnsureProjectAccessAsync(
        User actor,
        Project project,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                project.CompanyId,
                project.ConstructionSiteId,
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You are not authorized to access this project's site.");
        }
    }

    private async Task EnsureMilestoneAccessAsync(
        User actor,
        Milestone milestone,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        var projectSite = await _dbContext.Projects
            .Where(project =>
                project.Id == milestone.ProjectId &&
                project.CompanyId == milestone.CompanyId &&
                !project.IsDeleted)
            .Select(project => new
            {
                project.CompanyId,
                project.ConstructionSiteId
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (projectSite is null ||
            !await UserSiteScope.HasAccessToSiteAsync(
                _dbContext,
                actor,
                projectSite.CompanyId,
                projectSite.ConstructionSiteId,
                cancellationToken))
        {
            throw new MilestoneManagementException(
                "You are not authorized to access this milestone's project site.");
        }
    }

    private static void EnsureProjectCanBeModified(
        Project project)
    {
        if (project.Status is
            ProjectStatus.Completed or
            ProjectStatus.Cancelled or
            ProjectStatus.Closed)
        {
            throw new MilestoneManagementException(
                $"Milestones cannot be modified while the project is {project.Status}.");
        }
    }

    private static bool IsSuperAdmin(User user)
    {
        return HasRole(user, AppRoles.SuperAdmin);
    }

    private static bool HasRole(
        User user,
        string roleName)
    {
        return user.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                string.Equals(
                    x.Role.Name,
                    roleName,
                    StringComparison.OrdinalIgnoreCase));
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new MilestoneManagementException(
                "Milestone name is required.");
        }
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private async Task<string> GetNextMilestoneNumberAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var existingNumbers = await _dbContext.Milestones
            .IgnoreQueryFilters()
            .Where(x => x.CompanyId == companyId)
            .Select(x => x.MilestoneNumber)
            .ToListAsync(cancellationToken);

        var highestNumber = 0;

        foreach (var value in existingNumbers)
        {
            if (value.StartsWith("MS-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value.Substring(3), out var number) &&
                number > highestNumber)
            {
                highestNumber = number;
            }
        }

        return $"MS-{checked(highestNumber + 1):D6}";
    }

    private static MilestoneResponse Map(
        Milestone milestone)
    {
        return new MilestoneResponse(
            milestone.Id,
            milestone.MilestoneNumber,
            milestone.CompanyId,
            milestone.ProjectId,
            milestone.ProjectPhaseId,
            milestone.Name,
            milestone.Description,
            milestone.PlannedDate,
            milestone.ActualDate,
            milestone.Status == MilestoneStatus.Completed,
            milestone.CreatedAtUtc);
    }
}