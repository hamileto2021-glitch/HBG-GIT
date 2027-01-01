using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CSM.Application.Common.Email;
using CSM.Application.Common.Security;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[Authorize, ApiController, Route("api/auth/gmail")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GmailLinkController(ApplicationDbContext db, IPasswordHasher passwords,
    MfaService mfa, IDataProtectionProvider protection, IEmailSender mail) : ControllerBase
{
    public record Start(string Address, string Password, string? Factor);
    public record Confirm(string Code);
    private record Pending(string Address, string Code, DateTime Expires, int Remaining);
    private IDataProtector Protector(User user) =>
        protection.CreateProtector("CSM.GmailLink.v1", user.Id.ToString(), user.PasswordHash);

    private async Task<User?> Account(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return null;
        return await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.IsActive && !u.IsDeleted &&
            (u.CompanyId == null || (u.Company!.IsActive && !u.Company.IsDeleted)), ct);
    }

    private async Task<bool> Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    [AllowAnonymous, HttpPost("google-ticket"), EnableRateLimiting("google-ticket")]
    public async Task<IActionResult> Ticket([FromServices] GoogleIdentity google, [FromQuery] bool link, CancellationToken ct)
    {
        var user = link ? await Account(ct) : null;
        if (link && user?.VerifiedGmail == null) return Unauthorized();
        var challenge = google.Issue(user?.Id);
        return challenge == null ? StatusCode(503) : Ok(challenge);
    }

    public record ChangeGoogle(string Password, string? Factor, bool Remove, string? Credential, string? Ticket);

    [HttpPost("google"), EnableRateLimiting("login")]
    public async Task<IActionResult> Change(ChangeGoogle input, [FromServices] GoogleIdentity google, CancellationToken ct)
    {
        var user = await Account(ct);
        if (user?.VerifiedGmail == null || user.MustChangePassword || user.LockedUntilUtc > DateTime.UtcNow)
            return Unauthorized();
        if (input.Remove != (user.GoogleSubject != null)) return Conflict();
        if (!passwords.Verify(input.Password, user.PasswordHash) ||
            (mfa.Status(user).Enabled && !mfa.Verify(user, input.Factor))) return BadRequest();
        if (input.Remove) user.GoogleSubject = null;
        else
        {
            var identity = await google.Verify(input.Credential, input.Ticket, user.Id, ct);
            if (identity == null || !identity.Email.Equals(user.VerifiedGmail, StringComparison.OrdinalIgnoreCase))
                return BadRequest();
            user.GoogleSubject = identity.Subject;
        }
        try { return await Save(ct) ? NoContent() : Conflict(); }
        catch (DbUpdateException) { return Conflict(); }
    }

    [HttpGet]
    public async Task<IActionResult> Review(CancellationToken ct)
    {
        var user = await Account(ct);
        if (user == null) return Unauthorized();
        return Ok(new { address = user.VerifiedGmail, googleLinked = user.GoogleSubject != null, requiresFactor = mfa.Status(user).Enabled });
    }

    [HttpPost("start"), EnableRateLimiting("login")]
    public async Task<IActionResult> Begin(Start input, CancellationToken ct)
    {
        var user = await Account(ct);
        if (user == null) return Unauthorized();
        if (user.VerifiedGmail != null) return Conflict();
        var address = input.Address.Trim().ToLowerInvariant();
        if (address.Length > 74 || !System.Text.RegularExpressions.Regex.IsMatch(address,
            @"\A[a-z0-9]+(?:\.[a-z0-9]+)*@gmail\.com\z", System.Text.RegularExpressions.RegexOptions.NonBacktracking))
            return BadRequest();
        if (!passwords.Verify(input.Password, user.PasswordHash) ||
            (mfa.Status(user).Enabled && !mfa.Verify(user, input.Factor))) return BadRequest();

        var code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8");
        var pending = new Pending(address, code, DateTime.UtcNow.AddMinutes(10), 5);
        user.GmailChallenge = Protector(user).Protect(JsonSerializer.Serialize(pending));
        if (!await Save(ct)) return Conflict();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await mail.SendAsync(address, "HBG CSM email verification",
                $"<p>Enter <strong>{code}</strong> in HBG CSM to link your Gmail address. It expires in 10 minutes.</p>" +
                "<p>Never share this code. If you did not request it, ignore this message.</p>", limit.Token);
        }
        catch (Exception ex) when (ex is System.Net.Mail.SmtpException or InvalidOperationException
            or OperationCanceledException or FormatException)
        {
            user.GmailChallenge = null;
            await Save(CancellationToken.None);
            return StatusCode(503);
        }
        return NoContent();
    }

    [HttpPost("confirm"), EnableRateLimiting("login")]
    public async Task<IActionResult> Verify(Confirm input, CancellationToken ct)
    {
        var user = await Account(ct);
        if (user == null) return Unauthorized();
        if (user.VerifiedGmail != null || user.GmailChallenge == null) return Conflict();
        Pending? challenge;
        try { challenge = JsonSerializer.Deserialize<Pending>(Protector(user).Unprotect(user.GmailChallenge)); }
        catch (CryptographicException) { challenge = null; }
        if (challenge == null || challenge.Expires <= DateTime.UtcNow)
        {
            user.GmailChallenge = null;
            await Save(ct);
            return StatusCode(410);
        }
        if (input.Code.Trim() != challenge.Code)
        {
            user.GmailChallenge = challenge.Remaining <= 1 ? null :
                Protector(user).Protect(JsonSerializer.Serialize(challenge with { Remaining = challenge.Remaining - 1 }));
            if (!await Save(ct)) return Conflict();
            return challenge.Remaining <= 1 ? StatusCode(410) : BadRequest();
        }
        // Invalidate outstanding links previously delivered to the old address.
        var now = DateTime.UtcNow;
        var existing = await db.PasswordResetTokens.Where(t => t.UserId == user.Id &&
            t.UsedAtUtc == null && t.ExpiresAtUtc > now).ToListAsync(ct);
        foreach (var token in existing) token.UsedAtUtc = now;
        user.VerifiedGmail = challenge.Address;
        user.GmailChallenge = null;
        if (!await Save(ct)) return Conflict();
        return Ok(new { address = user.VerifiedGmail });
    }
}
