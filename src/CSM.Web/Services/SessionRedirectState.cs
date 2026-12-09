using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace CSM.Web.Services;

public sealed class SessionRedirectState(
    ProtectedSessionStorage sessionStorage,
    NavigationManager navigation)
{
    private bool _redirecting;

    public async Task RedirectToLoginAsync()
    {
        if (_redirecting)
            return;

        _redirecting = true;

        try
        {
            await sessionStorage.DeleteAsync("jwt");
            await sessionStorage.DeleteAsync("refreshToken");
            await sessionStorage.DeleteAsync("userName");
            await sessionStorage.DeleteAsync("email");
            await sessionStorage.DeleteAsync("roles");
        }
        catch
        {
            // Continue to login even if browser storage cannot be cleared.
        }

        var currentPath = navigation
            .ToBaseRelativePath(navigation.Uri)
            .Split('?', '#')[0]
            .Trim('/');

        if (!string.Equals(
            currentPath,
            "login",
            StringComparison.OrdinalIgnoreCase))
        {
            navigation.NavigateTo("/login", forceLoad: true);
        }
    }
}
