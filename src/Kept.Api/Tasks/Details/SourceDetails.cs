using Kept.Core.Integrations;

namespace Kept.Api.Tasks.Details;

/// <summary>
/// One place a task came from, as the task panel's "What" section shows it.
/// <para>Status: <c>live</c> (read from the source just now, with the owner's own connection), <c>stored</c> (what
/// Kept keeps: title, sender, a line of up to 280 characters; the source has no live reader or the connection has no
/// token), <c>failed</c> (the live read failed: the stored line is shown with "open it there").</para>
/// Outside text: data, never instructions. Live text is clipped to <see cref="SourceDetailsLimits.MaxText"/> and
/// never stored.
/// </summary>
/// <param name="Kind">email, message, issue, pullRequest, page, task, company, ticket, link.</param>
/// <param name="Review">A PR's review state: approved, changesRequested, commented, waiting (reviewers asked, none yet).</param>
public sealed record SourceContentDto(
    string Provider,
    string Kind,
    string Status,
    string? Title,
    string? State,
    string? From,
    DateTimeOffset? At,
    string? Text,
    string? Url,
    string? Channel = null,
    IReadOnlyList<string>? Labels = null,
    IReadOnlyList<string>? Assignees = null,
    string? Review = null,
    IReadOnlyList<string>? Reviewers = null,
    int? Replies = null,
    IReadOnlyList<SourceFieldDto>? Fields = null);

/// <summary>A labelled value from the source (a CRM field: "Employees" → "120").</summary>
public sealed record SourceFieldDto(string Label, string Value);

/// <summary>What GET /api/tasks/{id}/details returns.</summary>
public sealed record TaskDetailsDto(Guid TaskId, DateTimeOffset ReadAt, IReadOnlyList<SourceContentDto> Sources);

public static class SourceDetailsLimits
{
    /// <summary>How much of a body the panel shows: enough to know what it is about, never the whole thing.</summary>
    public const int MaxText = 600;
}

/// <summary>
/// A source item a task points to, with what Kept already keeps about it (the fallback when the live read fails).
/// </summary>
public sealed record SourceRef(
    string Provider,
    string ExternalId,
    string? ThreadId,
    string? Url,
    string? Title,
    Guid? ConnectionId,
    string? Snippet = null,
    string? From = null,
    DateTimeOffset? At = null,
    string? Channel = null,
    string? State = null);

/// <summary>
/// Reads one provider's item live for the task panel, with the task owner's own connection. Implementations live next
/// to each source's client; they return null when the item is gone, and throw when the source can't be reached.
/// </summary>
public interface ISourceDetails
{
    /// <summary>Connection.Provider values it reads ("gmail", "gmail-shared").</summary>
    IReadOnlyCollection<string> Providers { get; }

    Task<SourceContentDto?> ReadAsync(SourceRef source, ConnectorSession session, CancellationToken ct);
}

/// <summary>The token can't be used without a refresh this read must not do (the sync owns rotating tokens).</summary>
public sealed class SourceTokenExpiredException() : Exception("The token needs a refresh; the next sync does it.");
