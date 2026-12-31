using Microsoft.Extensions.Options;
using CSM.Application.Common.Security;
using CSM.Infrastructure.Email;
using CSM.Application.Common.Exceptions;
using Microsoft.EntityFrameworkCore;
using CSM.Infrastructure.Persistence;
using CSM.Api.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using OtpNet;
using Xunit;

public class MfaTests
{
    [Fact]
    public void EnrollmentRequiresProofAndCodesAreSingleUse()
    {
        var service = new MfaService(new EphemeralDataProtectionProvider());
        var user = new User();
        var key = service.Begin(user);
        Assert.DoesNotContain(key, user.MfaState!);
        Assert.False(service.Status(user).Enabled);
        var code = new Totp(Base32Encoding.ToBytes(key)).ComputeTotp();
        Assert.False(service.Verify(user, code));
        Assert.False(service.Verify(user, "invalid", true));
        Assert.True(service.Verify(user, code, true));
        Assert.True(service.Status(user).Enabled);
        Assert.False(service.Verify(user, code));
        Assert.Throws<InvalidOperationException>(() => service.Begin(user));
        var codes = service.ReplaceCodes(user);
        Assert.Equal(10, service.Status(user).Remaining);
        Assert.True(service.Verify(user, codes[0]));
        Assert.False(service.Verify(user, codes[0]));
        Assert.Equal(9, service.Status(user).Remaining);
        service.ReplaceCodes(user);
        Assert.False(service.Verify(user, codes[1]));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() =>
            service.Status(new User { MfaState = user.MfaState }));
    }

    [Fact]
    public async Task RemovalRequiresPasswordAndFactorAndRevokesSessions()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var service = new MfaService(new EphemeralDataProtectionProvider());
        var hasher = new PasswordHasher();
        var user = new User { PasswordHash = hasher.Hash("test-password") };
        var key = service.Begin(user);
        Assert.True(service.Verify(user, new Totp(Base32Encoding.ToBytes(key)).ComputeTotp(), true));
        var recovery = service.ReplaceCodes(user)[0];
        db.Users.Add(user);
        var token = new RefreshToken { UserId = user.Id };
        db.RefreshTokens.Add(token);
        await db.SaveChangesAsync();
        var controller = new MfaController(db, service, hasher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "test"))
                }
            }
        };
        Assert.IsType<BadRequestResult>(await controller.Update("remove", new("wrong", recovery), default));
        Assert.IsType<BadRequestResult>(await controller.Update("remove", new("test-password", null), default));
        Assert.True(service.Status(user).Enabled);
        Assert.IsType<OkObjectResult>(await controller.Update("remove", new("test-password", recovery), default));
        Assert.Null(user.MfaState);
        Assert.NotNull(token.RevokedAtUtc);
    }

    private sealed class Tokens : ITokenService
    {
        public string GenerateAccessToken(User user, IReadOnlyCollection<string> roles, Guid sessionId) => "access";
        public string GenerateRefreshToken() => "refresh";
        public string HashRefreshToken(string token) => "hash";
    }

    [Fact]
    public async Task PasswordAloneCannotIssueTokensAfterEnrollment()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var service = new MfaService(new EphemeralDataProtectionProvider());
        var hasher = new PasswordHasher();
        var user = new User
        {
            PasswordHash = hasher.Hash("test-password"),
            Email = "user@example.com",
            NormalizedEmail = "USER@EXAMPLE.COM"
        };
        var key = service.Begin(user);
        Assert.True(service.Verify(user, new Totp(Base32Encoding.ToBytes(key)).ComputeTotp(), true));
        var recovery = service.ReplaceCodes(user)[0];
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var auth = new AuthService(db, hasher, service, new Tokens(), Options.Create(new JwtSettings()),
            null!, Options.Create(new PasswordResetSettings()));
        await Assert.ThrowsAsync<AuthenticationException>(() =>
            auth.LoginAsync(new(user.Email, "test-password", null), null));
        Assert.Empty(db.RefreshTokens);
        await auth.LoginAsync(new(user.Email, "test-password", null, recovery), null);
        Assert.Single(db.RefreshTokens);
        await Assert.ThrowsAsync<AuthenticationException>(() =>
            auth.LoginAsync(new(user.Email, "test-password", null, recovery), null));
        Assert.Single(db.RefreshTokens);
    }
}
