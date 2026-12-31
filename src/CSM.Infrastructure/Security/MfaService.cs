using System.Security.Cryptography;
using System.Text.Json;
using CSM.Domain.Entities.Identity;
using Microsoft.AspNetCore.DataProtection;
using OtpNet;

namespace CSM.Infrastructure.Security;

public sealed class MfaService(IDataProtectionProvider protection)
{
    private sealed record Factor(string Key, DateTime Created, long? Step, List<string> Hashes);

    private IDataProtector Protector(User user) =>
        protection.CreateProtector("CSM.MFA.v1", user.Id.ToString());

    private Factor? Read(User user) => user.MfaState is null ? null :
        JsonSerializer.Deserialize<Factor>(Protector(user).Unprotect(user.MfaState))
            ?? throw new CryptographicException();

    private void Save(User user, Factor factor) =>
        user.MfaState = Protector(user).Protect(JsonSerializer.Serialize(factor));

    public (bool Enabled, int Remaining) Status(User user)
    {
        var factor = Read(user);
        return (factor?.Step != null, factor?.Hashes.Count ?? 0);
    }

    public string Begin(User user)
    {
        if (Status(user).Enabled) throw new InvalidOperationException();
        var key = Base32Encoding.ToString(RandomNumberGenerator.GetBytes(20));
        Save(user, new Factor(key, DateTime.UtcNow, null, []));
        return key;
    }

    private static string Hash(string code) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)));

    public bool Verify(User user, string? input, bool enrolling = false)
    {
        var factor = Read(user);
        if (factor == null || factor.Step.HasValue == enrolling) return false;
        if (enrolling && factor.Created.AddMinutes(10) <= DateTime.UtcNow) return false;
        var code = input?.Trim().ToUpperInvariant() ?? "";
        if (code.Length == 6 && code.All(char.IsAsciiDigit) &&
            new Totp(Base32Encoding.ToBytes(factor.Key)).VerifyTotp(code, out var step, new VerificationWindow(1, 1))
            && step > (factor.Step ?? -1))
        {
            Save(user, factor with { Step = step });
            return true;
        }
        if (enrolling || code.Length != 24 || !factor.Hashes.Remove(Hash(code))) return false;
        Save(user, factor);
        return true;
    }

    public string[] ReplaceCodes(User user)
    {
        var factor = Read(user);
        if (factor?.Step == null) throw new InvalidOperationException();
        var codes = Enumerable.Range(0, 10)
            .Select(_ => Convert.ToHexString(RandomNumberGenerator.GetBytes(12))).ToArray();
        Save(user, factor with { Hashes = codes.Select(Hash).ToList() });
        return codes;
    }
}
