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
    private readonly object _lock = new();
    private bool _disposed;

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
        var cancellationToken = cancellation.Token;

        lock (_lock)
        {
            if (_disposed)
            {
                cancellation.Dispose();
                return;
            }

            _dismissals[notification.Id] = cancellation;
        }

        OnNotification?.Invoke(notification);
        _ = AutoDismissAsync(notification.Id, cancellationToken);
    }

    public void Dismiss(Guid id)
    {
        CancellationTokenSource? cancellation = null;

        lock (_lock)
        {
            if (_dismissals.Remove(id, out var existing))
                cancellation = existing;
        }

        if (cancellation is not null)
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
        CancellationTokenSource[] cancellations;

        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            cancellations = _dismissals.Values.ToArray();
            _dismissals.Clear();
        }

        foreach (var cancellation in cancellations)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }
}
