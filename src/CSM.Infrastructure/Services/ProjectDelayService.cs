using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.ProjectDelays;
using CSM.Application.Projects.ProjectDelays.Dtos;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class ProjectDelayService : IProjectDelayService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public ProjectDelayService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<ProjectDelayResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? projectId,
        Guid? siteId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view project delays.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        var query = _context.ProjectDelays
            .AsNoTracking()
            .Where(x =>
                !x.IsDeleted &&
                (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                (scope.CanAccessAllSites ||
                 scope.AccessibleSiteIds.Contains(
                     x.Project.ConstructionSiteId)));

        if (projectId.HasValue)
        {
            await ProjectDataAccess.EnsureProjectAccessAsync(
                _context,
                scope,
                projectId.Value,
                cancellationToken);

            query = query.Where(x => x.ProjectId == projectId.Value);
        }

        if (siteId.HasValue)
        {
            await ProjectDataAccess.EnsureSiteAccessAsync(
                _context,
                scope,
                siteId.Value,
                cancellationToken);

            query = query.Where(
                x => x.Project.ConstructionSiteId == siteId.Value);
        }

        return await query
            .OrderByDescending(x => x.DelayDate)
            .Select(MapToResponse)
            .ToListAsync(cancellationToken);
    }

    public async Task<ProjectDelayResponse?> GetByIdAsync(
        Guid currentUserId,
        Guid delayId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view project delays.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        return await _context.ProjectDelays
            .AsNoTracking()
            .Where(x =>
                x.Id == delayId &&
                !x.IsDeleted &&
                (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                (scope.CanAccessAllSites ||
                 scope.AccessibleSiteIds.Contains(
                     x.Project.ConstructionSiteId)))
            .Select(MapToResponse)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ProjectDelayResponse> CreateAsync(
        Guid currentUserId,
        CreateProjectDelayRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to create project delays.",
            cancellationToken);

        if (request.ProjectId == Guid.Empty)
            throw new ProjectManagementException("A valid project is required.");

        ValidateRequest(
            request.DelayDate,
            request.Category,
            request.Title,
            request.Description,
            request.MitigationAction,
            request.TimeImpactDays,
            request.CostImpact);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        var projectAccess = await ProjectDataAccess.GetProjectAccessAsync(
            _context,
            scope,
            request.ProjectId,
            cancellationToken,
            requireOperationalSite: true);

        if (request.SiteId != Guid.Empty &&
            request.SiteId != projectAccess.SiteId)
        {
            throw new ProjectManagementException(
                "The selected site does not belong to the selected project.");
        }

        var delay = new CSM.Domain.Entities.Projects.ProjectDelay
        {
            CompanyId = projectAccess.CompanyId,
            ProjectId = request.ProjectId,
            DelayDate = request.DelayDate.ToDateTime(TimeOnly.MinValue),
            Category = request.Category.ToString(),
            Title = request.Title.Trim(),
            Description = request.Description?.Trim() ?? string.Empty,
            DelayDays = request.TimeImpactDays,
            ActionTaken = request.MitigationAction?.Trim(),
            IsResolved = false
        };

        _context.ProjectDelays.Add(delay);
        await _context.SaveChangesAsync(cancellationToken);

        return Map(delay, projectAccess.SiteId);
    }

    public async Task<ProjectDelayResponse?> UpdateAsync(
        Guid currentUserId,
        Guid delayId,
        UpdateProjectDelayRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to modify project delays.",
            cancellationToken);

        ValidateRequest(
            request.DelayDate,
            request.Category,
            request.Title,
            request.Description,
            request.MitigationAction,
            request.TimeImpactDays,
            request.CostImpact);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        var delay = await _context.ProjectDelays
            .Include(x => x.Project)
            .FirstOrDefaultAsync(
                x => x.Id == delayId &&
                     !x.IsDeleted &&
                     (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                     (scope.CanAccessAllSites ||
                      scope.AccessibleSiteIds.Contains(
                          x.Project.ConstructionSiteId)),
                cancellationToken);

        if (delay is null)
            return null;

        var wasResolved = delay.IsResolved;

        delay.DelayDate = request.DelayDate.ToDateTime(TimeOnly.MinValue);
        delay.Category = request.Category.ToString();
        delay.Title = request.Title.Trim();
        delay.Description = request.Description?.Trim() ?? string.Empty;
        delay.DelayDays = request.TimeImpactDays;
        delay.ActionTaken = request.MitigationAction?.Trim();
        delay.IsResolved = request.IsResolved;

        if (!wasResolved && request.IsResolved)
            delay.ResolvedDate = DateTime.UtcNow;
        else if (wasResolved && !request.IsResolved)
            delay.ResolvedDate = null;

        await _context.SaveChangesAsync(cancellationToken);

        return Map(delay, delay.Project.ConstructionSiteId);
    }

    public async Task<bool> DeleteAsync(
        Guid currentUserId,
        Guid delayId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to delete project delays.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        var delay = await _context.ProjectDelays
            .FirstOrDefaultAsync(
                x => x.Id == delayId &&
                     !x.IsDeleted &&
                     (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                     (scope.CanAccessAllSites ||
                      scope.AccessibleSiteIds.Contains(
                          x.Project.ConstructionSiteId)),
                cancellationToken);

        if (delay is null)
            return false;

        _context.ProjectDelays.Remove(delay);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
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

    private static void ValidateRequest(
        DateOnly delayDate,
        DelayCategory category,
        string? title,
        string? description,
        string? mitigationAction,
        int timeImpactDays,
        decimal costImpact)
    {
        if (delayDate == default)
            throw new ProjectManagementException(
                "A valid delay date is required.");

        if (!Enum.IsDefined(typeof(DelayCategory), category))
            throw new ProjectManagementException(
                "The selected delay category is invalid.");

        if (string.IsNullOrWhiteSpace(title))
            throw new ProjectManagementException(
                "A delay title is required.");

        if (title.Trim().Length > 200)
            throw new ProjectManagementException(
                "The delay title cannot exceed 200 characters.");

        if (string.IsNullOrWhiteSpace(description))
            throw new ProjectManagementException(
                "A delay description is required.");

        if (description.Trim().Length > 2000)
            throw new ProjectManagementException(
                "The delay description cannot exceed 2,000 characters.");

        if (mitigationAction?.Trim().Length > 1000)
            throw new ProjectManagementException(
                "The mitigation action cannot exceed 1,000 characters.");

        if (timeImpactDays < 0)
            throw new ProjectManagementException(
                "Time impact days cannot be negative.");

        if (costImpact != 0m)
            throw new ProjectManagementException(
                "Cost impact is not currently supported for project delays.");
    }

    private static ProjectDelayResponse Map(
        CSM.Domain.Entities.Projects.ProjectDelay delay,
        Guid siteId) =>
        new(
            delay.Id,
            delay.ProjectId,
            siteId,
            DateOnly.FromDateTime(delay.DelayDate),
            Enum.TryParse<DelayCategory>(
                delay.Category,
                out var category)
                ? category
                : DelayCategory.Other,
            delay.Title,
            delay.Description,
            delay.DelayDays,
            0m,
            delay.ActionTaken,
            delay.IsResolved);

    private static System.Linq.Expressions.Expression<
        Func<CSM.Domain.Entities.Projects.ProjectDelay, ProjectDelayResponse>>
        MapToResponse =>
        delay => new ProjectDelayResponse(
            delay.Id,
            delay.ProjectId,
            delay.Project.ConstructionSiteId,
            DateOnly.FromDateTime(delay.DelayDate),
            delay.Category == "Weather" ? DelayCategory.Weather :
            delay.Category == "Material" ? DelayCategory.Material :
            delay.Category == "Labor" ? DelayCategory.Labor :
            delay.Category == "Equipment" ? DelayCategory.Equipment :
            delay.Category == "Client" ? DelayCategory.Client :
            delay.Category == "Design" ? DelayCategory.Design :
            delay.Category == "Permit" ? DelayCategory.Permit :
            DelayCategory.Other,
            delay.Title,
            delay.Description,
            delay.DelayDays,
            0m,
            delay.ActionTaken,
            delay.IsResolved);
}
