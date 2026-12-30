namespace Kept.Core.Integrations;

/// <summary>
/// The connector contract. Each source implements the capabilities it has; the sync runner calls them with the
/// connection's decrypted credentials and stored cursor. Kept never writes back to a source in v1.
/// </summary>
public interface IConnector
{
    /// <summary>"google-calendar", "gmail", "twenty"… (matches <see cref="Connection.Provider"/>).</summary>
    string Provider { get; }
}

/// <summary>Busy time, leave and holidays for a person.</summary>
public interface ICalendarSource : IConnector
{
    Task<CalendarPage> ReadCalendarAsync(ConnectorSession session, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

/// <summary>Mailbox threads that may start a response clock, read as metadata only.</summary>
public interface ITriggerSource : IConnector
{
    /// <param name="senders">Only threads from these senders (domains or emails) are fetched; everything else is never read.</param>
    Task<IReadOnlyList<MailThreadRef>> FindThreadsAsync(ConnectorSession session, IReadOnlyCollection<string> senders, DateTimeOffset since, CancellationToken ct);

    Task<IReadOnlyList<MailMessage>> ReadThreadAsync(ConnectorSession session, string threadId, CancellationToken ct);

    /// <summary>The link that opens a thread in the mailbox; null for the provider's default (Gmail).</summary>
    string? ThreadUrl(string mailbox, string threadId) => null;
}

/// <summary>The CRM's client list: companies and people, their tier and account owner. Twenty now, HubSpot later.</summary>
public interface IClientDirectory : IConnector
{
    Task<ClientDirectory> ReadClientsAsync(ConnectorSession session, CancellationToken ct);
}

/// <summary>A connection's credentials and cursor for one sync. Changes are encrypted and saved after the sync.</summary>
public sealed class ConnectorSession(string credentials, string? cursor)
{
    /// <summary>Provider-specific JSON (tokens, API key, settings). Decrypted only for the sync.</summary>
    public string Credentials { get; set; } = credentials;
    public string? Cursor { get; set; } = cursor;
    public bool CredentialsChanged { get; private set; }

    public void UpdateCredentials(string credentials)
    {
        Credentials = credentials;
        CredentialsChanged = true;
    }
}

public sealed record CalendarPage(IReadOnlyList<CalendarItem> Items, IReadOnlyList<string> Removed, bool FullWindow);

/// <summary>An event as the calendar reports it, before Kept classifies it.</summary>
/// <param name="OrganisedByOther">Someone else made it: "OOO" on it may be about them.</param>
public sealed record CalendarItem(
    string ExternalId,
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool AllDay,
    bool OutOfOffice,
    bool Free,
    IReadOnlyList<string> OtherAttendees,
    string? Url,
    bool OrganisedByOther = false);

public sealed record MailThreadRef(string ThreadId);

public sealed record ClientDirectory(IReadOnlyList<CrmClient> Clients, IReadOnlyList<CrmOwner> Owners);

/// <summary>A company or a person in the CRM. Tier is the raw value of the configured tier field.</summary>
/// <param name="AutoAdded">
/// The CRM added it on its own from the mailboxes and calendars it reads, and the admin hasn't asked to count such
/// records: it is a client only once something marks it as one (see <c>CrmSync</c>).
/// </param>
public sealed record CrmClient(CrmRecordKind Kind, string ExternalId, string Name, string? Domain, IReadOnlyList<string> Emails, string? CompanyExternalId, string? Tier, string? OwnerExternalId,
    bool AutoAdded = false);

/// <summary>A CRM user who can own accounts, matched to Kept by email.</summary>
public sealed record CrmOwner(string ExternalId, string Email);
