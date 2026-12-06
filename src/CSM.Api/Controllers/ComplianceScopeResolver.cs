using CSM.Domain.Constants;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

internal static class ComplianceScopeResolver
{
    public static async Task<List<Guid>?> GetAssignedSiteIdsAsync(
        ApplicationDbContext dbContext,
        Guid userId,
        Guid? companyId,
        bool isSuperAdmin,
        bool hasCompanyWideSiteAccess,
        CancellationToken cancellationToken)
    {
        var actor = await dbContext.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(user => user.UserRoles)
                .ThenInclude(userRole => userRole.Role)
            .Where(user =>
                user.Id == userId &&
                user.IsActive &&
                !user.IsDeleted)
            .FirstOrDefaultAsync(cancellationToken);

        if (actor is null)
        {
            throw new UnauthorizedAccessException(
                "Authenticated user is inactive or does not exist.");
        }

        var activeRoles = actor.UserRoles
            .Where(userRole =>
                !userRole.IsDeleted &&
                userRole.Role is not null &&
                !userRole.Role.IsDeleted)
            .Select(userRole => userRole.Role.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var actorIsSuperAdmin =
            activeRoles.Contains(AppRoles.SuperAdmin);

        if (actorIsSuperAdmin)
        {
            return null;
        }

        if (!companyId.HasValue ||
            !actor.CompanyId.HasValue ||
            actor.CompanyId.Value != companyId.Value)
        {
            throw new UnauthorizedAccessException(
                "Authenticated user has no valid company scope.");
        }

        var assignedSiteIds = await dbContext.UserSiteAccesses
            .AsNoTracking()
            .Where(access =>
                access.UserId == actor.Id &&
                access.CompanyId == companyId.Value &&
                access.IsActive &&
                !access.IsDeleted &&
                access.Site.IsActive &&
                !access.Site.IsDeleted)
            .Select(access => access.SiteId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var isCompanyAdmin =
            activeRoles.Contains(AppRoles.CompanyAdmin);

        if (isCompanyAdmin)
        {
            return null;
        }

        var isSiteManager =
            activeRoles.Contains(AppRoles.SiteManager);

        var isAccountant =
            activeRoles.Contains(AppRoles.Accountant);

        if (assignedSiteIds.Count == 0 &&
            (isSiteManager || isAccountant))
        {
            return null;
        }

        return assignedSiteIds;
    }
}
