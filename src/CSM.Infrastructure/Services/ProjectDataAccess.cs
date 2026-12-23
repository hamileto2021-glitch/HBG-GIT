using CSM.Domain.Constants;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

internal sealed record ProjectDataScope(
    Guid? CompanyId,
    bool IsSuperAdmin,
    bool CanAccessAllSites,
    IQueryable<Guid> AccessibleSiteIds);

internal sealed record ProjectAccessDetails(
    Guid SiteId,
    Guid CompanyId);

internal static class ProjectDataAccess
{
    public static async Task<ProjectDataScope> GetScopeAsync(
        ApplicationDbContext context,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await context.Users
            .AsNoTracking()
            .Include(x => x.UserRoles)
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new UnauthorizedAccessException(
                "The authenticated user is unavailable.");

        var roles = user.UserRoles
            .Where(x => !x.IsDeleted && !x.Role.IsDeleted)
            .Select(x => x.Role.Name)
            .ToList();

        var isSuperAdmin = roles.Any(role =>
            string.Equals(
                role,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

        if (isSuperAdmin)
        {
            return new ProjectDataScope(
                null,
                true,
                true,
                context.UserSiteAccesses
                    .AsNoTracking()
                    .Where(x => false)
                    .Select(x => x.SiteId));
        }

        if (!user.CompanyId.HasValue)
        {
            throw new UnauthorizedAccessException(
                "The authenticated user is not assigned to a company.");
        }

        var companyId = user.CompanyId.Value;

        var accessibleSiteIds = context.UserSiteAccesses
            .AsNoTracking()
            .Where(access =>
                access.UserId == userId &&
                access.CompanyId == companyId &&
                access.IsActive &&
                !access.IsDeleted &&
                access.Site.IsActive &&
                !access.Site.IsDeleted)
            .Select(access => access.SiteId);

        var hasActiveSiteAssignments = await accessibleSiteIds
            .AnyAsync(cancellationToken);

        var canAccessAllSites =
            !hasActiveSiteAssignments &&
            user.UserRoles.Any(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted &&
                (string.Equals(userRole.Role.Name, AppRoles.CompanyAdmin, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(userRole.Role.Name, AppRoles.Administrator, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(userRole.Role.Name, AppRoles.SiteManager, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(userRole.Role.Name, AppRoles.Accountant, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(userRole.Role.Name, AppRoles.HrOfficer, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(userRole.Role.Name, AppRoles.HROfficer, StringComparison.OrdinalIgnoreCase)));

        return new ProjectDataScope(
            companyId,
            false,
            canAccessAllSites,
            accessibleSiteIds);
    }

    public static async Task EnsureSiteAccessAsync(
        ApplicationDbContext context,
        ProjectDataScope scope,
        Guid siteId,
        CancellationToken cancellationToken)
    {
        await GetSiteCompanyIdAsync(
            context,
            scope,
            siteId,
            cancellationToken);
    }

    public static async Task<Guid> GetSiteCompanyIdAsync(
        ApplicationDbContext context,
        ProjectDataScope scope,
        Guid siteId,
        CancellationToken cancellationToken)
    {
        var site = await context.ConstructionSites
            .AsNoTracking()
            .Where(x =>
                x.Id == siteId &&
                !x.IsDeleted &&
                (scope.IsSuperAdmin ||
                 x.CompanyId == scope.CompanyId) &&
                (scope.IsSuperAdmin ||
                 scope.CanAccessAllSites ||
                 scope.AccessibleSiteIds.Contains(x.Id)))
            .Select(x => new
            {
                x.CompanyId
            })
            .SingleOrDefaultAsync(cancellationToken);

        return site?.CompanyId
            ?? throw new UnauthorizedAccessException(
                "You are not authorized to access this site.");
    }

    public static async Task<bool> IsOperationalSiteAsync(
        ApplicationDbContext context,
        Guid siteId,
        CancellationToken cancellationToken)
    {
        return await context.ConstructionSites
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(x =>
                x.Id == siteId &&
                !x.IsDeleted &&
                x.IsActive &&
                x.Status != SiteStatus.Completed &&
                x.Status != SiteStatus.Closed,
                cancellationToken);
    }

    public static async Task<Guid> EnsureProjectAccessAsync(
        ApplicationDbContext context,
        ProjectDataScope scope,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var access = await GetProjectAccessAsync(
            context,
            scope,
            projectId,
            cancellationToken);

        return access.SiteId;
    }

    public static async Task<ProjectAccessDetails> GetProjectAccessAsync(
        ApplicationDbContext context,
        ProjectDataScope scope,
        Guid projectId,
        CancellationToken cancellationToken,
        bool requireOperationalSite = false)
    {
        var project = await context.Projects
            .AsNoTracking()
            .Where(x =>
                x.Id == projectId &&
                !x.IsDeleted &&
                (scope.IsSuperAdmin ||
                 x.CompanyId == scope.CompanyId))
            .Select(x => new
            {
                x.ConstructionSiteId,
                ProjectCompanyId = x.CompanyId,
                SiteCompanyId = x.ConstructionSite.CompanyId,
                SiteIsDeleted = x.ConstructionSite.IsDeleted,
                SiteIsActive = x.ConstructionSite.IsActive,
                SiteStatus = x.ConstructionSite.Status
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (project is null ||
            project.SiteIsDeleted ||
            project.ProjectCompanyId != project.SiteCompanyId ||
            (requireOperationalSite &&
             (!project.SiteIsActive ||
              project.SiteStatus == SiteStatus.Completed ||
              project.SiteStatus == SiteStatus.Closed)))
        {
            throw new UnauthorizedAccessException(
                "You are not authorized to access this project.");
        }

        await EnsureSiteAccessAsync(
            context,
            scope,
            project.ConstructionSiteId,
            cancellationToken);

        return new ProjectAccessDetails(
            project.ConstructionSiteId,
            project.ProjectCompanyId);
    }
}
