using System.Security.Claims;
using CSM.Application.Common.Security;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CSM.Api.Controllers;

[Authorize, ApiController, Route("api/auth/mfa")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MfaController(ApplicationDbContext db, MfaService mfa, IPasswordHasher passwords,
    CSM.Infrastructure.Email.AccountAlerts? alerts = null) : ControllerBase
{
    private Task<CSM.Domain.Entities.Identity.User?> Account(CancellationToken ct)
    {
        var id = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return db.Users.SingleOrDefaultAsync(u => u.Id == id && u.IsActive &&
            (u.CompanyId == null || u.Company!.IsActive), ct);
    }

    [HttpGet]
    public async Task<IActionResult> Review(CancellationToken ct)
    {
        var user = await Account(ct);
        if (user == null) return Unauthorized();
        var status = mfa.Status(user);
        return Ok(new { status.Enabled, status.Remaining });
    }

    public record Change(string Password, string? Code);

    [HttpPost("{operation}"), EnableRateLimiting("login")]
    public async Task<IActionResult> Update(string operation, Change change, CancellationToken ct)
    {
        var user = await Account(ct);
        if (user == null) return Unauthorized();
        if (!passwords.Verify(change.Password, user.PasswordHash)) return BadRequest();
        var enabled = mfa.Status(user).Enabled;
        string? key = null;
        string[]? codes = null;
        switch (operation)
        {
            case "begin" when !enabled:
                key = mfa.Begin(user);
                break;
            case "confirm" when !enabled:
                if (!mfa.Verify(user, change.Code, enrolling: true)) return BadRequest();
                codes = mfa.ReplaceCodes(user);
                break;
            case "replace" when enabled:
                if (!mfa.Verify(user, change.Code)) return BadRequest();
                codes = mfa.ReplaceCodes(user);
                break;
            case "remove" when enabled:
                if (!mfa.Verify(user, change.Code)) return BadRequest();
                user.MfaState = null;
                break;
            default:
                return Conflict();
        }
        if (operation is "confirm" or "remove")
        {
            var sessions = await db.RefreshTokens.Where(t => t.UserId == user.Id &&
                t.RevokedAtUtc == null).ToListAsync(ct);
            foreach (var session in sessions)
            {
                session.RevokedAtUtc = DateTime.UtcNow;
                session.ConcurrencyToken = Guid.NewGuid();
            }
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        if (alerts != null && operation != "begin")
            await alerts.SecurityAsync(user.Id, operation switch
            {
                "confirm" => "An authenticator was enabled on your account.",
                "remove" => "Your authenticator was removed and MFA was disabled.",
                _ => "Your recovery codes were replaced."
            });
        var status = mfa.Status(user);
        return Ok(new { status.Enabled, status.Remaining, key, codes });
    }
}
