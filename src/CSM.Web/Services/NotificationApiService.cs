using System.Net.Http.Headers;
using System.Net.Http.Json;
using CSM.Web.Models.Notifications;

namespace CSM.Web.Services;

public sealed class NotificationApiService : INotificationApiService
{
    public event Action? OnNotificationsChanged;

    private readonly IHttpClientFactory _factory;
    private readonly AuthService _authService;
    private readonly object _unreadCountLock = new();
    private Task<int>? _unreadCountRequest;

    public NotificationApiService(
        IHttpClientFactory factory,
        AuthService authService)
    {
        _factory = factory;
        _authService = authService;
    }

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient("CSM.Api");

        var token = await _authService.GetTokenAsync();

        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    public async Task<IReadOnlyList<NotificationResponse>> GetAsync(
        CancellationToken cancellationToken = default)
    {
        var client = await ClientAsync();

        return await client.GetFromJsonAsync<List<NotificationResponse>>(
            "Notifications",
            cancellationToken) ?? [];
    }

    public Task<int> GetUnreadCountAsync(
        CancellationToken cancellationToken = default)
    {
        Task<int> request;

        lock (_unreadCountLock)
        {
            if (_unreadCountRequest is null || _unreadCountRequest.IsCompleted)
            {
                request = FetchUnreadCountAsync();
                _unreadCountRequest = request;
                _ = ClearUnreadCountRequestAsync(request);
            }
            else
            {
                request = _unreadCountRequest;
            }
        }

        return request.WaitAsync(cancellationToken);
    }

    private async Task<int> FetchUnreadCountAsync()
    {
        var token = await _authService.GetTokenAsync();
        if (string.IsNullOrWhiteSpace(token))
            return 0;

        var client = _factory.CreateClient("CSM.Api");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        return await client.GetFromJsonAsync<int>(
            "Notifications/unread-count");
    }

    private async Task ClearUnreadCountRequestAsync(Task<int> request)
    {
        try
        {
            await request;
        }
        catch
        {
            // The original callers receive the request failure.
        }
        finally
        {
            lock (_unreadCountLock)
            {
                if (ReferenceEquals(_unreadCountRequest, request))
                    _unreadCountRequest = null;
            }
        }
    }

    public async Task<NotificationResponse?> MarkReadAsync(
        Guid notificationId,
        bool isRead = true,
        CancellationToken cancellationToken = default)
    {
        var client = await ClientAsync();

        var response = await client.PatchAsJsonAsync(
            $"Notifications/{notificationId}/read",
            new
            {
                IsRead = isRead
            },
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(
                cancellationToken);

            throw new Exception(error);
        }

        var result = await response.Content
            .ReadFromJsonAsync<NotificationResponse>(
                cancellationToken: cancellationToken);

        OnNotificationsChanged?.Invoke();
        return result;
    }

    public async Task MarkAllReadAsync(
        CancellationToken cancellationToken = default)
    {
        var client = await ClientAsync();

        var response = await client.PostAsync(
            "Notifications/mark-all-read",
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(
                cancellationToken);

            throw new Exception(error);
        }

        OnNotificationsChanged?.Invoke();
    }
}
