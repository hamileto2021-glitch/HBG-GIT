using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace CSM.Web.Services;

public sealed class SessionRedirectState(
    ProtectedSessionStorage sessionStorage,
    NavigationManager navigation)
{
    private bool _redirecting;
    private readonly object sync = new();
    private bool savingCodes, redirectPending;

    public bool BeginRecoveryDisplay()
    {
        lock (sync)
        {
            if (_redirecting || savingCodes) return false;
            savingCodes = true;
            return true;
        }
    }

    public Task EndRecoveryDisplayAsync(bool requireLogin)
    {
        bool resume;
        lock (sync)
        {
            savingCodes = false;
            resume = redirectPending;
            redirectPending = false;
        }
        if (resume) NavigateToLogin();
        return requireLogin && !resume ? RedirectToLoginAsync() : Task.CompletedTask;
    }

    public async Task RedirectToLoginAsync()
    {
        lock (sync)
        {
            if (_redirecting) return;
            _redirecting = true;
        }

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

        // Credentials are cleared immediately. Only defer the automatic navigation.
        lock (sync)
        {
            if (savingCodes)
            {
                redirectPending = true;
                return;
            }
        }
        NavigateToLogin();
    }

    private void NavigateToLogin()
    {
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
