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

using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;

public class GoogleIdentityTests : IDisposable
{
    private readonly RSA rsa = RSA.Create(2048);
    private readonly GoogleIdentity google;
    public void Dispose() => rsa.Dispose();

    private sealed class Handler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://www.googleapis.com/oauth2/v3/certs", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    public GoogleIdentityTests()
    {
        var pub = rsa.ExportParameters(false);
        var json = System.Text.Json.JsonSerializer.Serialize(new { keys = new[] {
            new { kty = "RSA", kid = "test", use = "sig", alg = "RS256",
                n = Base64UrlEncoder.Encode(pub.Modulus!), e = Base64UrlEncoder.Encode(pub.Exponent!) } } });
        google = new GoogleIdentity("client", new HttpClient(new Handler(json)));
    }

    private string Sign(string nonce, string fault = "")
    {
        var key = new RsaSecurityKey(rsa) { KeyId = "test" };
        var jwt = new JwtSecurityToken(fault == "issuer" ? "other" : "https://accounts.google.com",
            fault == "audience" ? "other" : "client",
            [new Claim("sub", "123"), new Claim("email", "verified@gmail.com"),
             new Claim("email_verified", fault == "email" ? "false" : "true", ClaimValueTypes.Boolean),
             new Claim("nonce", fault == "nonce" ? "other" : nonce)],
            expires: DateTime.UtcNow.AddMinutes(fault == "expiry" ? -5 : 5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        var signed = new JwtSecurityTokenHandler().WriteToken(jwt);
        return fault == "signature" ? signed[..(signed.LastIndexOf('.') + 1)] + Base64UrlEncoder.Encode(new byte[256]) : signed;
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("nonce")]
    [InlineData("expiry")]
    [InlineData("email")]
    [InlineData("signature")]
    public async Task InvalidTokenFails(string fault)
    {
        var c = google.Issue(null)!;
        Assert.Null(await google.Verify(Sign(c.Nonce, fault), c.Ticket, null, default));
    }

    [Fact]
    public async Task TicketIsBoundToAccountAndSingleUse()
    {
        var owner = Guid.NewGuid();
        var login = google.Issue(null)!;
        Assert.Null(await google.Verify(Sign(login.Nonce), login.Ticket, owner, default));
        var c = google.Issue(owner)!;
        var token = Sign(c.Nonce);
        Assert.Equal("123", (await google.Verify(token, c.Ticket, owner, default))?.Subject);
        Assert.Null(await google.Verify(token, c.Ticket, owner, default));
    }

    [Fact]
    public async Task LinkAndRemoveRequirePasswordAndMatchingGmail()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var protection = new EphemeralDataProtectionProvider();
        var hasher = new PasswordHasher();
        var user = new User { Email = "user@csm.local", PasswordHash = hasher.Hash("correct"),
            VerifiedGmail = "another@gmail.com" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var api = new GmailLinkController(db, hasher, new MfaService(protection), protection, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "test")) } }
        };
        Task<IActionResult> Change(string password, bool remove = false)
        {
            var c = google.Issue(user.Id)!;
            return api.Change(new(password, null, remove, Sign(c.Nonce), c.Ticket), google, default);
        }
        Assert.IsType<BadRequestResult>(await Change("correct"));
        user.VerifiedGmail = "verified@gmail.com";
        await db.SaveChangesAsync();
        Assert.IsType<BadRequestResult>(await Change("wrong"));
        Assert.Null(user.GoogleSubject);
        Assert.IsType<NoContentResult>(await Change("correct"));
        Assert.Equal("123", user.GoogleSubject);
        Assert.IsType<BadRequestResult>(await Change("wrong", true));
        Assert.IsType<NoContentResult>(await Change("correct", true));
        Assert.Null(user.GoogleSubject);
        Assert.Equal("verified@gmail.com", user.VerifiedGmail);
    }

    private sealed class Tokens : ITokenService
    {
        public string GenerateAccessToken(User user, IReadOnlyCollection<string> roles, Guid sessionId) => "access";
        public string GenerateRefreshToken() => "refresh";
        public string HashRefreshToken(string token) => "hash";
    }

    [Fact]
    public async Task GoogleRequiresExplicitLinkAndMfa()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        var service = new MfaService(new EphemeralDataProtectionProvider());
        var hasher = new PasswordHasher();
        var user = new User
        {
            PasswordHash = hasher.Hash("test-password"),
            VerifiedGmail = "verified@gmail.com",
            Email = "user@example.com",
            NormalizedEmail = "USER@EXAMPLE.COM"
        };
        var key = service.Begin(user);
        Assert.True(service.Verify(user, new Totp(Base32Encoding.ToBytes(key)).ComputeTotp(), true));
        var recovery = service.ReplaceCodes(user)[0];
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var auth = new AuthService(db, hasher, service, new Tokens(), Options.Create(new JwtSettings()),
            null!, Options.Create(new PasswordResetSettings()), google: google);
        Task Login(string? code)
        {
            var c = google.Issue(null)!;
            return auth.LoginAsync(new("", "", null, code, Sign(c.Nonce), c.Ticket), null);
        }
        await Assert.ThrowsAsync<AuthenticationException>(() => Login(recovery));
        user.GoogleSubject = "123";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<AuthenticationException>(() => Login(null));
        Assert.Empty(db.RefreshTokens);
        await Login(recovery);
        Assert.Single(db.RefreshTokens);
    }
}
