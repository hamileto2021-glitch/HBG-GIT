using CSM.Application.Common.Email;
using CSM.Application.Common.Security;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Email;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

public class GmailRecoveryTests
{
    private sealed class Mail : IEmailSender
    {
        public List<(string To, string Body)> Messages { get; } = [];
        public bool Fail { get; init; }
        public Task SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken)
        {
            Messages.Add((recipient, htmlBody));
            if (Fail) throw new System.Net.Mail.SmtpException();
            return Task.CompletedTask;
        }
    }

    private static ApplicationDbContext Database() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Theory]
    [InlineData(null, "login@example.com", "login@example.com")]
    [InlineData("verified@gmail.com", "login@example.com", "verified@gmail.com")]
    [InlineData("verified@gmail.com", "verified@gmail.com", null)]
    public async Task RecoveryUsesOriginalLoginAndTrustedDestination(string? verified, string login, string? destination)
    {
        await using var db = Database();
        var user = new User { Email = "login@example.com", NormalizedEmail = "LOGIN@EXAMPLE.COM",
            VerifiedGmail = verified, GmailChallenge = "pending" };
        db.Users.Add(user);
        db.UserPreferences.Add(new UserPreferences { UserId = user.Id, EmailNotificationsEnabled = false });
        await db.SaveChangesAsync();
        var mail = new Mail();
        var auth = new AuthService(db, null!, null!, null!, Options.Create(new JwtSettings()), mail,
            Options.Create(new PasswordResetSettings { PublicWebUrl = "https://example.com" }));
        await auth.RequestPasswordResetAsync(new(login), null);
        if (destination == null)
        {
            Assert.Empty(mail.Messages);
            Assert.Empty(db.PasswordResetTokens);
            return;
        }
        var sent = Assert.Single(mail.Messages);
        Assert.Equal(destination, sent.To);
        Assert.Contains("https://example.com/reset-password?token=", sent.Body);
        Assert.DoesNotContain("pending", sent.Body);
        Assert.Equal(user.Id, Assert.Single(db.PasswordResetTokens).UserId);
    }

    [Theory]
    [InlineData(true, true, true, 2)]
    [InlineData(true, false, true, 1)]
    [InlineData(false, true, true, 0)]
    [InlineData(true, true, false, 0)]
    public async Task AlertsRespectSettings(bool email, bool security, bool linked, int expected)
    {
        await using var db = Database();
        var user = new User { VerifiedGmail = linked ? "verified@gmail.com" : null };
        db.Users.Add(user);
        db.UserPreferences.Add(new UserPreferences { UserId = user.Id,
            EmailNotificationsEnabled = email, SecurityAlertsEnabled = security });
        await db.SaveChangesAsync();
        var mail = new Mail();
        var service = new AccountAlerts(db, mail, NullLogger<AccountAlerts>.Instance);
        var reference = Guid.NewGuid();
        await service.SecurityAsync(user.Id, "Password changed");
        await service.ReceiptAsync(user.Id, reference);
        Assert.Equal(expected, mail.Messages.Count);
        Assert.All(mail.Messages, message => Assert.Equal("verified@gmail.com", message.To));
        if (expected > 0) Assert.Contains(reference.ToString(), mail.Messages.Last().Body);
    }

    [Fact]
    public async Task OptionalAlertFailureDoesNotThrow()
    {
        await using var db = Database();
        var user = new User { VerifiedGmail = "verified@gmail.com" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var mail = new Mail { Fail = true };
        await new AccountAlerts(db, mail, NullLogger<AccountAlerts>.Instance)
            .SecurityAsync(user.Id, "Password changed");
        Assert.Single(mail.Messages);
    }
}
