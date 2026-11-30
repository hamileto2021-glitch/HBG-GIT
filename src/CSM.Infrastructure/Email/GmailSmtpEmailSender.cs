using System.Net;
using System.Net.Mail;
using CSM.Application.Common.Email;
using Microsoft.Extensions.Options;

namespace CSM.Infrastructure.Email;

public sealed class GmailSmtpEmailSender : IEmailSender
{
    private readonly GmailSmtpSettings _settings;

    public GmailSmtpEmailSender(IOptions<GmailSmtpSettings> options)
    {
        _settings = options.Value;
    }

    public async Task SendAsync(
        string recipient,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.SenderEmail) ||
            string.IsNullOrWhiteSpace(_settings.AppPassword))
        {
            throw new InvalidOperationException(
                "Gmail SMTP credentials are not configured.");
        }

        using var message = new MailMessage
        {
            From = new MailAddress(_settings.SenderEmail, _settings.SenderName),
            Subject = subject,
            Body = htmlBody,
            IsBodyHtml = true
        };

        message.To.Add(new MailAddress(recipient));

        using var client = new SmtpClient("smtp.gmail.com", 587)
        {
            EnableSsl = true,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(
                _settings.SenderEmail,
                _settings.AppPassword)
        };

        await client.SendMailAsync(message, cancellationToken);
    }
}
