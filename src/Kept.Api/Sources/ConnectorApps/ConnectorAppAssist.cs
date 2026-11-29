namespace Kept.Api.Sources.ConnectorApps;

/// <summary>How the admin registers an app with the provider, fastest first.</summary>
public enum AssistKind
{
    /// <summary>One link opens the provider with Kept's settings filled in (Slack's "create app from manifest").</summary>
    ManifestLink,

    /// <summary>A Kept endpoint (<see cref="ConnectorAppAssist.StartPath"/>) returns a form that posts a manifest to the provider (GitHub Apps).</summary>
    ManifestPost,

    /// <summary>Numbered steps with deep links, and the values to paste.</summary>
    Guided,
}

/// <summary>A value the admin pastes into the provider's console exactly as shown.</summary>
public sealed record AssistValue(Localized Label, string Value);

/// <summary>
/// The guided setup for an app: the big primary action (<see cref="Url"/> or <see cref="StartPath"/>), the numbered
/// steps (a step may carry a URL in its text; the web app links it), and the exact values to paste, computed from the
/// address this install is reached at (or the <c>*_REDIRECT_URI</c> override). Tokens never leave the install: each
/// install registers its own app.
/// </summary>
public sealed record ConnectorAppAssist(AssistKind Kind, string? Url, string? StartPath, IReadOnlyList<Localized> Steps, IReadOnlyList<AssistValue> Values);

/// <summary>
/// Builds the assist for one app key. Register one per app in an <c>IServiceModule</c>:
/// <c>services.AddSingleton(new ConnectorAppAssistSource("github", http =&gt; ...))</c>. The last registration for a key wins.
/// </summary>
public sealed record ConnectorAppAssistSource(string Key, Func<HttpContext, ConnectorAppAssist> Build)
{
    /// <summary>The assist for <paramref name="key"/>, or null when no source knows it.</summary>
    public static ConnectorAppAssist? For(string key, HttpContext http, IEnumerable<ConnectorAppAssistSource> sources) =>
        sources.LastOrDefault(s => s.Key == key)?.Build(http);
}
