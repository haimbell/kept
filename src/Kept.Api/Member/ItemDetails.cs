namespace Kept.Api.Member;

/// <summary>A short note and a link for recurring work or a constant: what it is for and where it lives. Both optional.</summary>
public sealed record ItemDetailsRequest(string? Note, string? Link);

public static class ItemDetails
{
    public const int MaxNote = 500;
    public const int MaxLink = 2000;

    public static Dictionary<string, string[]> Validate(ItemDetailsRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Note?.Trim().Length > MaxNote)
        {
            errors["note"] = [$"Keep the note to {MaxNote} characters."];
        }

        if (request.Link is { } link && link.Trim().Length > 0
            && (link.Trim().Length > MaxLink || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")))
        {
            errors["link"] = ["Use a full web address, starting with https://."];
        }

        return errors;
    }

    /// <summary>Trimmed, with blanks as null.</summary>
    public static (string? Note, string? Link) Clean(ItemDetailsRequest request) =>
        (string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(), string.IsNullOrWhiteSpace(request.Link) ? null : request.Link.Trim());
}
