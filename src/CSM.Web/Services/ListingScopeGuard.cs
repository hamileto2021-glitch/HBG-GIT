namespace CSM.Web.Services;

internal static class ListingScopeGuard
{
    public static async Task EnsureAccessAsync(
        IAuthService auth,
        IProjectService projects,
        Guid? siteId)
    {
        var scope = await auth.GetCurrentUserScopeAsync();

        bool HasRole(string role) =>
            scope.Roles.Contains(
                role,
                StringComparer.OrdinalIgnoreCase);

        if (siteId == Guid.Empty)
            throw new UnauthorizedAccessException();

        if (siteId.HasValue)
        {
            var sites = await projects.GetOperationalSitesAsync();

            if (!sites.Any(x => x.Id == siteId.Value))
                throw new UnauthorizedAccessException();

            return;
        }

        if (HasRole("SuperAdmin"))
            return;

        var companyWide =
            HasRole("CompanyAdmin") ||
            HasRole("Administrator") ||
            HasRole("SiteManager") ||
            HasRole("Accountant") ||
            HasRole("HrOfficer") ||
            HasRole("HROfficer");

        if (scope.HasActiveSiteAccess || !companyWide)
            throw new UnauthorizedAccessException();
    }

    public static string ErrorMessage(Exception exception)
    {
        if (exception is UnauthorizedAccessException)
            return "You do not have access to this scope.";

        if (exception is HttpRequestException http)
        {
            if (http.StatusCode ==
                System.Net.HttpStatusCode.Unauthorized)
                return "Your session could not be restored. Please sign in again.";

            if (http.StatusCode ==
                System.Net.HttpStatusCode.Forbidden)
                return "You do not have permission to view these records.";
        }

        return "Unable to load records. Please retry.";
    }
}
