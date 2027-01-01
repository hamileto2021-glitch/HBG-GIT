using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace CSM.Infrastructure.Security;

public sealed class GoogleIdentity(string? clientId, HttpClient http)
{
    public record Identity(string Subject, string Email);
    public record Challenge(string ClientId, string Ticket, string Nonce);
    private readonly Dictionary<string, (Guid? Owner, DateTime Until)> tickets = new();
    private readonly SemaphoreSlim gate = new(1);
    private IList<SecurityKey> keys = [];
    private DateTime refresh;

    private static string Nonce(string ticket) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(ticket)));

    public Challenge? Issue(Guid? owner)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return null;
        lock (tickets)
        {
            var now = DateTime.UtcNow;
            foreach (var id in tickets.Where(x => x.Value.Until <= now).Select(x => x.Key).ToArray())
                tickets.Remove(id);
            if (tickets.Count >= 4096) return null;
            var ticket = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
            tickets.Add(ticket, (owner, now.AddMinutes(5)));
            return new(clientId, ticket, Nonce(ticket));
        }
    }

    private async Task<IList<SecurityKey>> Keys(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (DateTime.UtcNow >= refresh)
            {
                using var response = await http.GetAsync("https://www.googleapis.com/oauth2/v3/certs", ct);
                response.EnsureSuccessStatusCode();
                keys = new JsonWebKeySet(await response.Content.ReadAsStringAsync(ct)).GetSigningKeys();
                var ttl = response.Headers.CacheControl?.MaxAge ?? TimeSpan.FromMinutes(5);
                refresh = DateTime.UtcNow.AddSeconds(Math.Clamp(ttl.TotalSeconds, 0, 600));
            }
            return keys;
        }
        finally { gate.Release(); }
    }

    public async Task<Identity?> Verify(string? token, string? ticket, Guid? owner, CancellationToken ct)
    {
        if (ticket?.Length != 43 || token is not { Length: > 0 and < 16384 }) return null;
        lock (tickets)
        {
            if (!tickets.Remove(ticket, out var value) || value.Owner != owner ||
                value.Until <= DateTime.UtcNow) return null;
        }
        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var claims = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuers = ["https://accounts.google.com", "accounts.google.com"],
                ValidAudience = clientId, IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                IssuerSigningKeys = await Keys(ct), ValidateIssuerSigningKey = true,
                RequireSignedTokens = true, RequireExpirationTime = true, ValidateLifetime = true,
                ValidateIssuer = true, ValidateAudience = true, ClockSkew = TimeSpan.FromSeconds(30)
            }, out _);
            string? Get(string key) => claims.FindFirst(key)?.Value;
            if (Get("nonce") != Nonce(ticket) || (Get("azp") is string azp && azp != clientId) ||
                claims.FindAll("aud").Count() != 1 ||
                !string.Equals(Get("email_verified"), "true", StringComparison.OrdinalIgnoreCase) ||
                Get("sub") is not { Length: > 0 and <= 255 } sub ||
                Get("email") is not string email || !email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase))
                return null;
            return new(sub, email);
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException or HttpRequestException
            or OperationCanceledException or FormatException or System.Text.Json.JsonException) { return null; }
    }
}
