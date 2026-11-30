namespace CSM.Infrastructure.Email;

public sealed class GmailSmtpSettings
{
    public const string SectionName = "GmailSmtp";

    public string SenderEmail { get; set; } = string.Empty;
    public string AppPassword { get; set; } = string.Empty;
    public string SenderName { get; set; } = "HBG Construction";
}
