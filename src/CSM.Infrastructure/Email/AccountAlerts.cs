using CSM.Application.Common.Email;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CSM.Infrastructure.Email;

public sealed class AccountAlerts(ApplicationDbContext db, IEmailSender sender, ILogger<AccountAlerts> log)
{
    public Task SecurityAsync(Guid userId, string action) =>
        NotifyAsync(userId, true, "HBG CSM security alert",
            $"<p>{System.Net.WebUtility.HtmlEncode(action)}</p><p>If this was unexpected, contact your administrator immediately.</p>");

    public Task ReceiptAsync(Guid userId, Guid reference) =>
        NotifyAsync(userId, false, "HBG CSM privacy request received",
            $"<p>Your request was recorded for review.</p><p>Reference: {reference}</p><p>See Data Management for your request status.</p>");

    private async Task NotifyAsync(Guid id, bool security, string subject, string body)
    {
        // A delivery failure must not turn an already committed action into a failed request.
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var recipient = await db.Users.AsNoTracking()
                .Where(u => u.Id == id && u.IsActive && !u.IsDeleted && u.VerifiedGmail != null)
                .Where(u => !db.UserPreferences.Any(p => p.UserId == u.Id && !p.IsDeleted &&
                    (!p.EmailNotificationsEnabled || (security && !p.SecurityAlertsEnabled))))
                .Select(u => u.VerifiedGmail).SingleOrDefaultAsync(limit.Token);
            if (!string.IsNullOrWhiteSpace(recipient))
                await sender.SendAsync(recipient, subject, body, limit.Token);
        }
        catch (Exception ex)
        {
            log.LogWarning("Account notification failed ({FailureType}).", ex.GetType().Name);
        }
    }
}
