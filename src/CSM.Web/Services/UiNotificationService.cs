namespace CSM.Web.Services;

public enum UiNotificationType
{
    Success,
    Error,
    Warning,
    Info
}

public sealed record UiNotification(
    Guid Id,
    string Message,
    UiNotificationType Type);

public sealed class UiNotificationService : IDisposable
{
    private readonly Dictionary<Guid, CancellationTokenSource> _dismissals = [];

    public event Action<UiNotification>? OnNotification;
    public event Action<Guid>? OnDismiss;

    public void Show(
        string message,
        UiNotificationType type = UiNotificationType.Error)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var notification = new UiNotification(Guid.NewGuid(), message, type);
        var cancellation = new CancellationTokenSource();

        _dismissals[notification.Id] = cancellation;
        OnNotification?.Invoke(notification);

        _ = AutoDismissAsync(notification.Id, cancellation.Token);
    }

    public void Dismiss(Guid id)
    {
        if (_dismissals.Remove(id, out var cancellation))
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        OnDismiss?.Invoke(id);
    }

    private async Task AutoDismissAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken);
            Dismiss(id);
        }
        catch (OperationCanceledException)
        {
            // Manually dismissed or service disposed.
        }
    }

    public void Dispose()
    {
        foreach (var cancellation in _dismissals.Values)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        _dismissals.Clear();
    }
}
