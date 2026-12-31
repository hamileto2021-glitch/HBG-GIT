using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSM.Api.Controllers;
using CSM.Application.Common.Email;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using Xunit;

public sealed class GmailLinkTests
{
    private sealed class Mail : IEmailSender
    {
        public string? Code;
        public bool Fail;
        public Task SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken)
        {
            if (Fail) throw new System.Net.Mail.SmtpException();
            Code = Regex.Match(htmlBody, "[0-9]{8}").Value;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("success")]
    [InlineData("wrong-password")]
    [InlineData("expired")]
    [InlineData("mfa")]
    [InlineData("attempt-limit")]
    [InlineData("delivery-error")]
    [InlineData("other-account")]
    public async Task ProtectsAccountLink(string scenario)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var protection = new EphemeralDataProtectionProvider();
        var mfa = new MfaService(protection);
        var hasher = new PasswordHasher();
        var user = new User { Email = "test@csm.local", PasswordHash = hasher.Hash("test-password") };
        if (scenario == "mfa")
        {
            var key = mfa.Begin(user);
            Assert.True(mfa.Verify(user, new Totp(Base32Encoding.ToBytes(key)).ComputeTotp(), true));
        }
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var mail = new Mail { Fail = scenario == "delivery-error" };
        var api = new GmailLinkController(db, hasher, mfa, protection, mail);
        ClaimsPrincipal Principal(Guid id) => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString())], "test"));
        api.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = Principal(user.Id) }
        };
        const string address = "example@gmail.com";
        var start = await api.Begin(new(address, scenario == "wrong-password" ? "wrong" : "test-password", null), default);
        if (scenario is "wrong-password" or "mfa")
        {
            Assert.IsType<BadRequestResult>(start);
            Assert.Null(mail.Code);
            return;
        }
        if (mail.Fail)
        {
            Assert.Equal(503, Assert.IsType<StatusCodeResult>(start).StatusCode);
            Assert.Null(user.GmailChallenge);
            return;
        }
        Assert.IsType<NoContentResult>(start);
        Assert.Null(user.VerifiedGmail);
        Assert.Equal(8, mail.Code!.Length);
        var confirm = new GmailLinkController.Confirm(mail.Code);
        if (scenario == "expired")
        {
            var protector = protection.CreateProtector("CSM.GmailLink.v1", user.Id.ToString(), user.PasswordHash);
            user.GmailChallenge = protector.Protect(JsonSerializer.Serialize(new
            {
                Address = address, Code = mail.Code, Expires = DateTime.UtcNow.AddMinutes(-1), Remaining = 5
            }));
            await db.SaveChangesAsync();
            Assert.Equal(410, Assert.IsType<StatusCodeResult>(await api.Verify(confirm, default)).StatusCode);
            Assert.Null(user.VerifiedGmail);
            return;
        }
        if (scenario == "attempt-limit")
        {
            for (var i = 0; i < 5; i++) await api.Verify(new("wrong"), default);
            Assert.IsType<ConflictResult>(await api.Verify(confirm, default));
            Assert.Null(user.VerifiedGmail);
            return;
        }
        if (scenario == "other-account")
        {
            var other = new User { Email = "other@csm.local", NormalizedEmail = "OTHER@CSM.LOCAL" };
            db.Users.Add(other);
            await db.SaveChangesAsync();
            api.HttpContext.User = Principal(other.Id);
            Assert.IsType<ConflictResult>(await api.Verify(confirm, default));
            Assert.Null(other.VerifiedGmail);
            return;
        }
        Assert.IsType<OkObjectResult>(await api.Verify(confirm, default));
        Assert.Equal(address, user.VerifiedGmail);
        Assert.Equal("test@csm.local", user.Email);
        Assert.Null(user.GmailChallenge);
        Assert.IsType<ConflictResult>(await api.Verify(confirm, default));
    }
}
