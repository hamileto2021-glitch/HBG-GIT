using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

internal static class UserSiteScope
{
    public static Task<List<Guid>> GetActiveSiteIdsAsync(
        ApplicationDbContext dbContext,
        CSM.Domain.Entities.Identity.User actor,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var isSuperAdmin = actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

        if (isSuperAdmin)
        {
            return Task.FromResult(new List<Guid>());
        }

        return dbContext.UserSiteAccesses
            .AsNoTracking()
            .Where(access =>
                access.UserId == actor.Id &&
                access.CompanyId == companyId &&
                access.IsActive &&
                !access.IsDeleted &&
                access.Site.IsActive &&
                !access.Site.IsDeleted)
            .Select(access => access.SiteId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    public static bool HasCompanyWideSiteAccess(
        CSM.Domain.Entities.Identity.User actor)
    {
        return actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            (string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.CompanyAdmin,
                StringComparison.OrdinalIgnoreCase) ||
             string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.Administrator,
                StringComparison.OrdinalIgnoreCase) ||
             string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.SiteManager,
                StringComparison.OrdinalIgnoreCase) ||
             string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.Accountant,
                StringComparison.OrdinalIgnoreCase) ||
             string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.HrOfficer,
                StringComparison.OrdinalIgnoreCase) ||
             string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.HROfficer,
                StringComparison.OrdinalIgnoreCase)));
    }

    public static async Task<bool> HasAccessToSiteAsync(
        ApplicationDbContext dbContext,
        CSM.Domain.Entities.Identity.User actor,
        Guid companyId,
        Guid? siteId,
        CancellationToken cancellationToken)
    {
        var isSuperAdmin = actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            string.Equals(
                userRole.Role.Name,
                CSM.Domain.Constants.AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

        if (isSuperAdmin)
        {
            return true;
        }

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != companyId)
        {
            return false;
        }

        var assignedSiteIds = await GetActiveSiteIdsAsync(
            dbContext,
            actor,
            companyId,
            cancellationToken);

        if (assignedSiteIds.Count > 0)
        {
            return siteId.HasValue &&
                   assignedSiteIds.Contains(siteId.Value);
        }

        return HasCompanyWideSiteAccess(actor);
    }
}
