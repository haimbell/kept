using System.Collections.Concurrent;
using Kept.Api.Ai;

namespace Kept.Api.Tests;

/// <summary>Stands in for every AI vendor in tests: no live calls. Answers with <see cref="Reply"/> and reports fixed usage.</summary>
public sealed class FakeAiClient : IAiClient
{
    public Func<AiChatRequest, string> Reply { get; set; } = _ => """{"points":[{"text":"It's the quote for Ostra.","source":"task"}]}""";
    public int InputTokens { get; set; } = 1000;
    public int OutputTokens { get; set; } = 200;
    public ConcurrentQueue<(AiTarget Target, AiChatRequest Request)> Calls { get; } = new();

    public Task<AiChatResult> ChatAsync(AiTarget target, AiChatRequest request, CancellationToken ct)
    {
        Calls.Enqueue((target, request));
        return Task.FromResult(new AiChatResult(Reply(request), InputTokens, OutputTokens, 0));
    }

    /// <summary>What <see cref="CheckKeyAsync"/> says; the keys it was asked about are recorded.</summary>
    public Func<AiTarget, AiKeyProblem?> Check { get; set; } = t => t.ApiKey == "bad-key" ? AiKeyProblem.Rejected : null;

    /// <summary>The models a working key lists.</summary>
    public Func<AiTarget, IReadOnlyList<string>> ListedModels { get; set; } = t =>
        t.Kind == Kept.Core.Ai.AiProviderKind.Anthropic ? ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5"] : ["grok-4", "grok-4-fast"];

    public ConcurrentQueue<AiTarget> Checks { get; } = new();

    public Task<AiKeyCheck> CheckKeyAsync(AiTarget target, CancellationToken ct)
    {
        Checks.Enqueue(target);
        var problem = Check(target);
        return Task.FromResult(new AiKeyCheck(problem, problem is null ? ListedModels(target) : []));
    }

    public Task<AiEmbedResult> EmbedAsync(AiTarget target, IReadOnlyList<string> inputs, CancellationToken ct) =>
        Task.FromResult(new AiEmbedResult([.. inputs.Select(_ => new float[] { 1, 0, 0 })], inputs.Count * 10));
}
