namespace CSM.Web.Services;

public sealed class CurrentSiteContext
{
    public Guid? SelectedSiteId { get; private set; }

    public string SelectedSiteName { get; private set; } = "All sites";

    public event Action? Changed;

    public void SetSite(Guid? siteId, string? siteName)
    {
        var name = siteId.HasValue
            ? (string.IsNullOrWhiteSpace(siteName) ? "Selected site" : siteName)
            : "All sites";

        if (SelectedSiteId == siteId &&
            SelectedSiteName == name)
        {
            return;
        }

        SelectedSiteId = siteId;
        SelectedSiteName = name;

        Changed?.Invoke();
    }
}
