namespace Kept.Api.Email;

/// <summary>
/// Outgoing email over SMTP (Email__Host, Email__From, …), used for invites. Optional: without a host, Kept sends
/// nothing and the admin gets each invite link to pass on themselves.
/// </summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    /// <summary>"StartTls" (port 587), "SslOnConnect" (port 465) or "None" (a relay on the local network only).</summary>
    public string Security { get; set; } = "StartTls";

    /// <summary>Blank: the server takes mail without signing in.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    /// <summary>The sender address ("kept@example.com"). Required with a host.</summary>
    public string? From { get; set; }

    public string FromName { get; set; } = "Kept";

    public bool Enabled => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}
