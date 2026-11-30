namespace CSM.Infrastructure.Email;

public sealed class PasswordResetSettings
{
    public const string SectionName = "PasswordReset";
    public string PublicWebUrl { get; set; } = string.Empty;
}
