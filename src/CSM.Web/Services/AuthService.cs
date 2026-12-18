using System.Security.Cryptography;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CSM.Web.Models.Auth;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace CSM.Web.Services;

public class AuthService : IAuthService
{
    private readonly IHttpClientFactory _factory;
    private readonly ProtectedSessionStorage _sessionStorage;
    private string? _cachedAccessToken;

    private sealed class CurrentUserResponse
    {
        public string? UserId { get; set; }
        public string? CompanyId { get; set; }
        public string[] Roles { get; set; } = [];
        public bool HasActiveSiteAccess { get; set; }
        public Guid? DefaultSiteId { get; set; }
    }

    private IReadOnlyCollection<string>? _permissions;
    private readonly SemaphoreSlim _permissionsLock = new(1, 1);
    private string? _permissionsCacheToken;
    private DateTimeOffset _permissionsCacheTime;

    private Guid? _companyId;
    private string? _currentUserCacheToken;
    private CurrentUserResponse? _currentUserCache;
    private DateTimeOffset _currentUserCacheTime;

        public Guid? CompanyId => _companyId;

    public AuthService(
        IHttpClientFactory factory,
        ProtectedSessionStorage sessionStorage)
    {
        _factory = factory;
        _sessionStorage = sessionStorage;
    }

    public async Task<LoginResponse?> LoginAsync(LoginRequest request)
    {
        var client = _factory.CreateClient("CSM.Api");

        var response = await client.PostAsJsonAsync("auth/login", request);

        if (!response.IsSuccessStatusCode)
            return null;

        var json = await response.Content.ReadAsStringAsync();

        var result = JsonSerializer.Deserialize<LoginResponse>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        if (result is not null &&
            !string.IsNullOrWhiteSpace(result.AccessToken))
        {
            await _sessionStorage.SetAsync("jwt", result.AccessToken);
            _cachedAccessToken = result.AccessToken;
            ClearCurrentUserCache();
            await _sessionStorage.SetAsync("refreshToken", result.RefreshToken);
            _companyId = result.CompanyId;
            _permissions = null;
        }

        return result;
    }

    public async Task<bool> ForgotPasswordAsync(ForgotPasswordRequest request)
    {
        var client = _factory.CreateClient("CSM.Api");
        var response = await client.PostAsJsonAsync(
            "auth/forgot-password",
            request);

        return response.IsSuccessStatusCode;
    }

    public async Task<bool> ResetPasswordAsync(ResetPasswordRequest request)
    {
        var client = _factory.CreateClient("CSM.Api");
        var response = await client.PostAsJsonAsync(
            "auth/reset-password",
            request);

        return response.IsSuccessStatusCode;
    }

    public async Task<string?> GetRefreshTokenAsync()
    {
        try
        {
            var token = await _sessionStorage.GetAsync<string>("refreshToken");

            if (!token.Success || string.IsNullOrWhiteSpace(token.Value))
                return null;

            return token.Value;
        }
        catch (CryptographicException)
        {
            _cachedAccessToken = null;
            ClearCurrentUserCache();

            _permissions = null;
            _companyId = null;

            try
            {
                await _sessionStorage.DeleteAsync("jwt");
                await _sessionStorage.DeleteAsync("refreshToken");
            }
            catch
            {
                // Best effort: the user must sign in again.
            }

            return null;
        }
    }

    public async Task LogoutAsync()
    {
        // Best-effort: tell the API this token is no longer valid so it can
        // be revoked server-side. If this fails (offline, server down,
        // token already expired), we still clear local state below —
        // the user must not stay "signed in" locally just because the
        // API call didn't succeed.
        try
        {
            var client = _factory.CreateClient("CSM.Api");
            await ApplyAuthenticationAsync(client);
            var refreshToken = await GetRefreshTokenAsync();

            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                await client.PostAsJsonAsync(
                    "auth/logout",
                    new { RefreshToken = refreshToken });
            }
        }
        catch
        {
            // Ignored — local sign-out below still proceeds.
        }
        finally
        {
            await _sessionStorage.DeleteAsync("jwt");
            await _sessionStorage.DeleteAsync("refreshToken");
            _cachedAccessToken = null;
            ClearCurrentUserCache();

            _permissions = null;
            _companyId = null;
        }
    }

    // NEW METHOD
    public async Task<string?> GetTokenAsync()
    {
        if (!string.IsNullOrWhiteSpace(_cachedAccessToken))
            return _cachedAccessToken;

        try
        {
            var token = await _sessionStorage.GetAsync<string>("jwt");

            if (!token.Success || string.IsNullOrWhiteSpace(token.Value))
                return null;

            _cachedAccessToken = token.Value;
            return _cachedAccessToken;
        }
        catch (CryptographicException)
        {
            _cachedAccessToken = null;
            ClearCurrentUserCache();
            // The stored session was encrypted with a Data Protection
            // key that is no longer available. Treat it as signed out.
            _permissions = null;
            _companyId = null;

            try
            {
                await _sessionStorage.DeleteAsync("jwt");
                await _sessionStorage.DeleteAsync("refreshToken");
            }
            catch
            {
                // Best effort: the user must sign in again.
            }

            return null;
        }
    }

    public async Task<IReadOnlyCollection<string>> GetPermissionsAsync()
    {
        var token = await GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            return Array.Empty<string>();

        if (_permissions is not null &&
            string.Equals(_permissionsCacheToken, token, StringComparison.Ordinal) &&
            DateTimeOffset.UtcNow - _permissionsCacheTime < TimeSpan.FromSeconds(30))
        {
            return _permissions;
        }

        await _permissionsLock.WaitAsync();

        try
        {
            token = await GetTokenAsync();

            if (string.IsNullOrWhiteSpace(token))
                return Array.Empty<string>();

            if (_permissions is not null &&
                string.Equals(_permissionsCacheToken, token, StringComparison.Ordinal) &&
                DateTimeOffset.UtcNow - _permissionsCacheTime < TimeSpan.FromSeconds(30))
            {
                return _permissions;
            }

            var client = _factory.CreateClient("CSM.Api");
            await ApplyAuthenticationAsync(client);

            var response = await client.GetAsync("auth/permissions");

            if (!response.IsSuccessStatusCode)
                return Array.Empty<string>();

            var permissions =
                await response.Content.ReadFromJsonAsync<List<string>>();

            var currentToken = await GetTokenAsync();

            if (!string.Equals(currentToken, token, StringComparison.Ordinal))
                return Array.Empty<string>();

            _permissions = permissions ?? [];
            _permissionsCacheToken = token;
            _permissionsCacheTime = DateTimeOffset.UtcNow;

            return _permissions;
        }
        finally
        {
            _permissionsLock.Release();
        }
    }

    public async Task ApplyAuthenticationAsync(HttpClient httpClient)
    {
        var token = await GetTokenAsync();

        httpClient.DefaultRequestHeaders.Authorization = null;

        if (!string.IsNullOrWhiteSpace(token))
        {
            httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
        }
    }

    private void ClearCurrentUserCache()
    {
        _currentUserCache = null;
        _currentUserCacheToken = null;
        _currentUserCacheTime = default;
    }

    private async Task<CurrentUserResponse?> GetCurrentUserAsync(
        bool throwOnFailure = false)
    {
        var token = await GetTokenAsync();

        if (string.IsNullOrWhiteSpace(token))
            return null;

        if (_currentUserCache is not null &&
            string.Equals(_currentUserCacheToken, token, StringComparison.Ordinal) &&
            DateTimeOffset.UtcNow - _currentUserCacheTime < TimeSpan.FromSeconds(15))
        {
            return _currentUserCache;
        }

        var client = _factory.CreateClient("CSM.Api");
        await ApplyAuthenticationAsync(client);

        var response = await client.GetAsync("auth/me");

        if (!response.IsSuccessStatusCode)
        {
            if (throwOnFailure)
                throw new HttpRequestException(
                    $"Could not load current user scope: {(int)response.StatusCode}");

            return null;
        }

        var result = await response.Content.ReadFromJsonAsync<CurrentUserResponse>();

        if (result is null)
        {
            if (throwOnFailure)
                throw new InvalidOperationException(
                    "The current user scope response was empty.");

            return null;
        }

        _currentUserCache = result;
        _currentUserCacheToken = token;
        _currentUserCacheTime = DateTimeOffset.UtcNow;

        return result;
    }

    public async Task<string?> GetCurrentUserIdAsync()
    {
        var result = await GetCurrentUserAsync();
        return result?.UserId;
    }

    public async Task<Guid?> GetCurrentCompanyIdAsync()
    {
        var result = await GetCurrentUserAsync();

        if (result is null ||
            !Guid.TryParse(result.CompanyId, out var companyId))
            return null;

        return companyId;
    }

    public async Task<(string[] Roles, bool HasActiveSiteAccess)>
        GetCurrentUserScopeAsync()
    {
        if (string.IsNullOrWhiteSpace(await GetTokenAsync()))
            throw new HttpRequestException("No authenticated session is available.");

        var result = await GetCurrentUserAsync(throwOnFailure: true);

        return (result!.Roles, result.HasActiveSiteAccess);
    }

    public async Task<Guid?> GetCurrentDefaultSiteIdAsync()
    {
        var result = await GetCurrentUserAsync();
        return result?.DefaultSiteId;
    }

}
