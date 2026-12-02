using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Kept.Api.Email;

/// <param name="Text">The plain-text body, always sent.</param>
/// <param name="Html">The same message as HTML, for mail apps that show it.</param>
public sealed record EmailMessage(string To, string ToName, string Subject, string Text, string Html);

public interface IEmailSender
{
    /// <summary>Whether this install can send email at all (SMTP is set up).</summary>
    bool Enabled { get; }

    /// <summary>Sends one message. Throws when the server refuses it or can't be reached.</summary>
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>Sends through the SMTP server in <see cref="EmailOptions"/>, one connection per message (invites are rare).</summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public bool Enabled => options.Value.Enabled;

    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Enabled)
        {
            throw new InvalidOperationException("Email isn't set up (Email__Host, Email__From).");
        }

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(o.FromName, o.From!));
        mime.To.Add(new MailboxAddress(message.ToName, message.To));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();

        var security = o.Security.ToLowerInvariant() switch
        {
            "sslonconnect" => SecureSocketOptions.SslOnConnect,
            "none" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls,
        };
        using var smtp = new SmtpClient { Timeout = 20_000 };
        await smtp.ConnectAsync(o.Host!, o.Port, security, ct);
        if (!string.IsNullOrWhiteSpace(o.Username))
        {
            await smtp.AuthenticateAsync(o.Username, o.Password ?? "", ct);
        }

        await smtp.SendAsync(mime, ct);
        await smtp.DisconnectAsync(quit: true, ct);
    }
}
