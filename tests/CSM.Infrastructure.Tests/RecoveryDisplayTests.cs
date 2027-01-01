using CSM.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.JSInterop;
using Xunit;

public class RecoveryDisplayTests
{
    private sealed class Navigation : NavigationManager
    {
        public int Count;
        public Navigation() => Initialize("https://localhost/", "https://localhost/settings");
        protected override void NavigateToCore(string uri, bool forceLoad)
        {
            Assert.Equal("/login", uri);
            Assert.True(forceLoad);
            Count++;
        }
    }

    private sealed class Storage : IJSRuntime
    {
        public List<string> Calls { get; } = [];
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args)
        {
            Calls.Add(name + ":" + args?[0]);
            return ValueTask.FromResult(default(T)!);
        }
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken ct, object?[]? args)
            => InvokeAsync<T>(name, args);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ClearImmediatelyAndNavigateOnceAfterDisplay(bool expired, bool enrolled)
    {
        var nav = new Navigation();
        var js = new Storage();
        var state = new SessionRedirectState(new ProtectedSessionStorage(js, new EphemeralDataProtectionProvider()), nav);
        Assert.True(state.BeginRecoveryDisplay());
        Assert.False(state.BeginRecoveryDisplay());
        if (expired)
        {
            await state.RedirectToLoginAsync();
            Assert.Contains("sessionStorage.removeItem:jwt", js.Calls);
            Assert.Contains("sessionStorage.removeItem:refreshToken", js.Calls);
            await state.RedirectToLoginAsync();
        }
        Assert.Equal(0, nav.Count);
        await state.EndRecoveryDisplayAsync(enrolled);
        Assert.Equal(expired || enrolled ? 1 : 0, nav.Count);
        if (!expired && !enrolled)
        {
            await state.RedirectToLoginAsync();
            Assert.Equal(1, nav.Count);
        }
    }
}
