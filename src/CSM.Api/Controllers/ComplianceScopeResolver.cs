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
        if (isSuperAdmin) return null;

        if (!companyId.HasValue)
        {
            throw new UnauthorizedAccessException(
                "Authenticated user has no valid company scope.");
        }

        var siteIds = await dbContext.UserSiteAccesses
            .AsNoTracking()
            .Where(access => access.UserId == userId &&
                             access.CompanyId == companyId.Value &&
                             access.IsActive &&
                             !access.IsDeleted &&
                             access.Site.IsActive &&
                             !access.Site.IsDeleted)
            .Select(access => access.SiteId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return siteIds.Count == 0 && hasCompanyWideSiteAccess ? null : siteIds;
    }
}
