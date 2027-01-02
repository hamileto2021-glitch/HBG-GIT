namespace CSM.Web.Services;

// One instance per component. Keep conflicting row actions disabled through refresh.
internal sealed class PendingUiAction
{
    private (int Kind, Guid Row)? _current;
    public bool Busy => _current.HasValue;

    public string AriaBusy(int kind, Guid row) =>
        _current == (kind, row) ? "true" : "false";

    public async Task RunAsync(int kind, Guid row, Func<Task> action, UiNotificationService notifications)
    {
        if (Busy) return;
        _current = (kind, row);
        try
        {
            await action();
        }
        catch (Exception)
        {
            notifications.Show("Could not confirm the latest record. Refresh before retrying.", UiNotificationType.Error);
        }
        finally
        {
            _current = null;
        }
    }
}
