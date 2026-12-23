using CSM.Application.Common.Exceptions;
using CSM.Application.Projects;
using CSM.Application.Projects.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ProjectService : IProjectService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;
    private readonly ProjectProgressRecalculator _progressRecalculator;

    public ProjectService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator,
        ProjectProgressRecalculator progressRecalculator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
        _progressRecalculator = progressRecalculator;
    }

    public async Task<IReadOnlyCollection<ProjectResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? constructionSiteId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view projects.",
            cancellationToken);

        IQueryable<Project> query = _dbContext.Projects
            .AsNoTracking()
            .Include(x => x.ConstructionSite);

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue)
            {
                throw new ProjectManagementException(
                    "Current user is not assigned to a company.",
                    ManagementErrorType.Forbidden);
            }

            query = query.Where(
                x => x.CompanyId == actor.CompanyId.Value);

            var activeAssignments = _dbContext.UserSiteAccesses
                .AsNoTracking()
                .Where(access =>
                    access.UserId == actor.Id &&
                    access.CompanyId == actor.CompanyId.Value &&
                    access.IsActive &&
                    !access.IsDeleted &&
                    access.Site.IsActive &&
                    !access.Site.IsDeleted)
                .Select(access => access.SiteId);

            if (await activeAssignments.AnyAsync(cancellationToken))
            {
                query = query.Where(project =>
                    activeAssignments.Contains(project.ConstructionSiteId));
            }
            else if (!HasCompanyWideProjectAccess(actor))
            {
                query = query.Where(project => false);
            }
        }

        // Filter by selected construction site
        if (constructionSiteId.HasValue)
        {
            query = query.Where(x =>
                x.ConstructionSiteId == constructionSiteId.Value);
        }

        var projects = await query
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);

        return projects
            .Select(Map)
            .ToArray();
    }

    public async Task<ProjectResponse> GetByIdAsync(
        Guid currentUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view projects.",
            cancellationToken);

        var project = await GetProjectAsync(
            projectId,
            cancellationToken);

        EnsureProjectAccess(actor, project);

        return Map(project);
    }

    public async Task<ProjectResponse> CreateAsync(
        Guid currentUserId,
        CreateProjectRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to manage projects.",
            cancellationToken);

        ValidateInput(
            request.ProjectCode,
            request.Name,
            request.PlannedStartDate,
            request.PlannedEndDate,
            request.ContractValue);

        var site = await _dbContext.ConstructionSites
            .SingleOrDefaultAsync(
                x => x.Id == request.ConstructionSiteId,
                cancellationToken);

        if (site is null)
        {
            throw new ProjectManagementException(
                "Construction site was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
        }

        if (!site.IsActive ||
            site.Status == CSM.Domain.Enums.SiteStatus.Completed ||
            site.Status == CSM.Domain.Enums.SiteStatus.Closed)
        {
            throw new ProjectManagementException(
                "Cannot create a project for an inactive, completed, or closed construction site.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        if (!IsSuperAdmin(actor))
        {
            if (!actor.CompanyId.HasValue ||
                actor.CompanyId.Value != site.CompanyId)
            {
                throw new ProjectManagementException(
                    "You cannot create a project for a site outside your company.", CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }

            var hasActiveAssignments = await _dbContext.UserSiteAccesses
                .AnyAsync(
                    access =>
                        access.UserId == actor.Id &&
                        access.CompanyId == site.CompanyId &&
                        access.IsActive &&
                        !access.IsDeleted &&
                        access.Site.IsActive &&
                        !access.Site.IsDeleted,
                    cancellationToken);

            if (hasActiveAssignments)
            {
                var hasSiteAccess = await _dbContext.UserSiteAccesses
                    .AnyAsync(
                        access =>
                            access.UserId == actor.Id &&
                            access.SiteId == site.Id &&
                            access.CompanyId == site.CompanyId &&
                            access.IsActive &&
                            !access.IsDeleted &&
                            access.Site.IsActive &&
                            !access.Site.IsDeleted,
                        cancellationToken);

                if (!hasSiteAccess)
                {
                    throw new ProjectManagementException(
                        "You are not assigned to this project's site.",
                        CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
                }
            }
            else if (!HasCompanyWideProjectAccess(actor))
            {
                throw new ProjectManagementException(
                    "You are not assigned to this project's site.",
                    CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }
        }

        var normalizedCode =
            request.ProjectCode.Trim().ToUpperInvariant();

        var codeExists = await _dbContext.Projects
            .IgnoreQueryFilters()
            .AnyAsync(
                x =>
                    x.CompanyId == site.CompanyId &&
                    x.ProjectCode.ToUpper() == normalizedCode,
                cancellationToken);

        if (codeExists)
        {
            throw new ProjectManagementException(
                "A project with this code already exists in the company.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        var project = new Project
        {
            CompanyId = site.CompanyId,
            ConstructionSiteId = site.Id,
            ProjectCode = normalizedCode,
            Name = request.Name.Trim(),
            Description = Clean(request.Description),
            PlannedStartDate = request.PlannedStartDate,
            PlannedEndDate = request.PlannedEndDate,
            ContractValue = request.ContractValue,
            ProgressPercentage = 0m,
            Status = ProjectStatus.Draft
        };

        _dbContext.Projects.Add(project);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(project);
    }

    public async Task<ProjectResponse> UpdateAsync(
        Guid currentUserId,
        Guid projectId,
        UpdateProjectRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to manage projects.",
            cancellationToken);

        var project = await GetProjectAsync(
            projectId,
            cancellationToken);

        EnsureProjectAccess(actor, project);

        ValidateInput(
            project.ProjectCode,
            request.Name,
            request.PlannedStartDate,
            request.PlannedEndDate,
            request.ContractValue);

        if (project.Status is
            ProjectStatus.Completed or
            ProjectStatus.Cancelled or
            ProjectStatus.Closed)
        {
            throw new ProjectManagementException(
                $"A {project.Status} project cannot be edited.");
        }

        project.Name = request.Name.Trim();
        project.Description = Clean(request.Description);
        project.PlannedStartDate = request.PlannedStartDate;
        project.PlannedEndDate = request.PlannedEndDate;
        project.ContractValue = request.ContractValue;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(project);
    }

    public async Task<ProjectResponse> ChangeStatusAsync(
        Guid currentUserId,
        Guid projectId,
        ChangeProjectStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to manage projects.",
            cancellationToken);

        var project = await GetProjectAsync(
            projectId,
            cancellationToken);

        EnsureProjectAccess(actor, project);

        if (project.Status == request.Status)
        {
            return Map(project);
        }

        if (!IsValidTransition(
                project.Status,
                request.Status))
        {
            throw new ProjectManagementException(
                $"Invalid project status transition from {project.Status} to {request.Status}.");
        }

        if (request.Status == ProjectStatus.Completed)
        {
            await _progressRecalculator.RecalculateAsync(
                project.Id,
                project.CompanyId,
                null,
                cancellationToken);

            await ValidateProjectCompletionAsync(
                project,
                cancellationToken);
        }
        var today = DateOnly.FromDateTime(
            DateTime.UtcNow);

        if (request.Status == ProjectStatus.Active &&
            !project.ActualStartDate.HasValue)
        {
            project.ActualStartDate = today;
        }

        if (request.Status == ProjectStatus.Completed &&
            !project.ActualEndDate.HasValue)
        {
            project.ActualEndDate = today;
        }

        project.Status = request.Status;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return Map(project);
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
            throw new ProjectManagementException(
                "Current user was not found or is inactive.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
        }

        return user;
    }

    private async Task<Project> GetProjectAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Projects
            .Include(p => p.ConstructionSite)
                .ThenInclude(s => s.Company)
            .SingleOrDefaultAsync(
                x => x.Id == projectId,
                cancellationToken)
            ?? throw new ProjectManagementException(
                "Project was not found.", CSM.Application.Common.Exceptions.ManagementErrorType.NotFound);
    }


    private void EnsureProjectAccess(
        User actor,
        Project project)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != project.CompanyId)
        {
            throw new ProjectManagementException(
                "You cannot access a project outside your company.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }

        var hasActiveAssignments = _dbContext.UserSiteAccesses.Any(access =>
            access.UserId == actor.Id &&
            access.CompanyId == project.CompanyId &&
            access.IsActive &&
            !access.IsDeleted &&
            access.Site.IsActive &&
            !access.Site.IsDeleted);

        if (!hasActiveAssignments)
        {
            if (!HasCompanyWideProjectAccess(actor))
            {
                throw new ProjectManagementException(
                    "You are not assigned to this project's site.",
                    CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
            }

            return;
        }

        var hasProjectSiteAssignment = _dbContext.UserSiteAccesses.Any(access =>
            access.UserId == actor.Id &&
            access.CompanyId == project.CompanyId &&
            access.SiteId == project.ConstructionSiteId &&
            access.IsActive &&
            !access.IsDeleted &&
            access.Site.IsActive &&
            !access.Site.IsDeleted);

        if (!hasProjectSiteAssignment)
        {
            throw new ProjectManagementException(
                "You are not assigned to this project's site.",
                CSM.Application.Common.Exceptions.ManagementErrorType.Forbidden);
        }
    }

    private async Task ValidateProjectCompletionAsync(
        Project project,
        CancellationToken cancellationToken)
    {
        var phases = await _dbContext.ProjectPhases
            .AsNoTracking()
            .Where(x =>
                x.ProjectId == project.Id &&
                x.CompanyId == project.CompanyId)
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.Status,
                x.ProgressPercentage
            })
            .ToListAsync(cancellationToken);

        if (phases.Count == 0)
        {
            throw new ProjectManagementException(
                "The project cannot be completed because it has no project phases.", CSM.Application.Common.Exceptions.ManagementErrorType.Conflict);
        }

        var incompletePhases = phases
            .Where(x => x.Status != ProjectPhaseStatus.Completed)
            .ToArray();

        if (incompletePhases.Length > 0)
        {
            var names = string.Join(
                ", ",
                incompletePhases.Select(x => x.Name));

            throw new ProjectManagementException(
                $"The project cannot be completed until all project phases are completed. Incomplete phases: {names}.");
        }

        var incompleteTasks = await _dbContext.WorkTasks
            .AsNoTracking()
            .Where(x =>
                x.ProjectId == project.Id &&
                x.CompanyId == project.CompanyId &&
                x.Status != WorkTaskStatus.Completed &&
                x.Status != WorkTaskStatus.Cancelled)
            .Select(x => x.TaskNumber)
            .ToListAsync(cancellationToken);

        if (incompleteTasks.Count > 0)
        {
            var taskNumbers = string.Join(
                ", ",
                incompleteTasks);

            throw new ProjectManagementException(
                $"The project cannot be completed while work tasks remain incomplete: {taskNumbers}.");
        }

       var incompleteMilestones = await _dbContext.Milestones
           .AsNoTracking()
           .Where(x =>
               x.ProjectId == project.Id &&
               x.CompanyId == project.CompanyId &&
               x.Status != MilestoneStatus.Completed)
           .Select(x => x.Name)
           .ToListAsync(cancellationToken);

        if (incompleteMilestones.Count > 0)
        {
            var names = string.Join(
                ", ",
                incompleteMilestones);

            throw new ProjectManagementException(
                $"The project cannot be completed until all milestones are completed: {names}.");
        }

        if (project.ProgressPercentage < 100m)
        {
            throw new ProjectManagementException(
                $"The project cannot be completed because progress is {project.ProgressPercentage:0.##}%.");
        }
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

    private static bool IsSuperAdmin(User user)
    {
        return HasRole(user, AppRoles.SuperAdmin);
    }

    private static bool HasCompanyWideProjectAccess(User user)
    {
        return UserSiteScope.HasCompanyWideSiteAccess(user);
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

    private static void ValidateInput(
        string projectCode,
        string name,
        DateOnly? plannedStartDate,
        DateOnly? plannedEndDate,
        decimal contractValue)
    {
        if (string.IsNullOrWhiteSpace(projectCode))
        {
            throw new ProjectManagementException(
                "Project code is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ProjectManagementException(
                "Project name is required.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (contractValue < 0)
        {
            throw new ProjectManagementException(
                "Contract value cannot be negative.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }

        if (plannedStartDate.HasValue &&
            plannedEndDate.HasValue &&
            plannedEndDate.Value <
            plannedStartDate.Value)
        {
            throw new ProjectManagementException(
                "Planned end date cannot be earlier than planned start date.", CSM.Application.Common.Exceptions.ManagementErrorType.Validation);
        }
    }

    private static bool IsValidTransition(
        ProjectStatus current,
        ProjectStatus next)
    {
        return current switch
        {
            ProjectStatus.Draft =>
                next is ProjectStatus.Planning
                    or ProjectStatus.Cancelled,

            ProjectStatus.Planning =>
                next is ProjectStatus.Active
                    or ProjectStatus.Cancelled,

            ProjectStatus.Active =>
                next is ProjectStatus.OnHold
                    or ProjectStatus.Completed
                    or ProjectStatus.Cancelled,

            ProjectStatus.OnHold =>
                next is ProjectStatus.Active
                    or ProjectStatus.Completed
                    or ProjectStatus.Cancelled,

            ProjectStatus.Completed =>
                next == ProjectStatus.Closed,

            ProjectStatus.Cancelled => false,

            ProjectStatus.Closed => false,

            _ => false
        };
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static ProjectResponse Map(Project project)
    {
        return new ProjectResponse(
            project.Id,

            project.CompanyId,
            project.ConstructionSite?.Company?.Name ?? "Hamilton Business Group",

            project.ConstructionSiteId,
            project.ConstructionSite?.Name ?? "Unknown Site",

            project.ProjectCode,
            project.Name,
            project.Description,

            project.PlannedStartDate,
            project.PlannedEndDate,
            project.ActualStartDate,
            project.ActualEndDate,

            project.ContractValue,
            project.ProgressPercentage,

            project.Status,
            project.CreatedAtUtc
        );
    }
}
