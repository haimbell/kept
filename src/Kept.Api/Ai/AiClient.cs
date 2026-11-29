using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Messages;
using Kept.Core.Ai;

namespace Kept.Api.Ai;

/// <summary>
/// The real vendors: Anthropic through the official SDK, OpenAI and any OpenAI-compatible endpoint (Ollama, vLLM,
/// LM Studio, and the xAI Grok and Google Gemini presets the web app offers) through their chat-completions and
/// embeddings HTTP API.
/// </summary>
public sealed class AiClient(IHttpClientFactory http) : IAiClient
{
    public const string OpenAiBase = "https://api.openai.com/v1";

    public Task<AiChatResult> ChatAsync(AiTarget target, AiChatRequest request, CancellationToken ct) =>
        target.Kind == AiProviderKind.Anthropic ? AnthropicChatAsync(target, request, ct) : OpenAiChatAsync(target, request, ct);

    public Task<AiEmbedResult> EmbedAsync(AiTarget target, IReadOnlyList<string> inputs, CancellationToken ct) =>
        target.Kind == AiProviderKind.Anthropic
            ? throw new NotSupportedException("Anthropic has no embeddings API; use an OpenAI-compatible provider for search embeddings.")
            : OpenAiEmbedAsync(target, inputs, ct);

    public const string AnthropicBase = "https://api.anthropic.com";

    public async Task<AiKeyCheck> CheckKeyAsync(AiTarget target, CancellationToken ct)
    {
        HttpRequestMessage request;
        if (target.Kind == AiProviderKind.Anthropic)
        {
            var root = (string.IsNullOrWhiteSpace(target.Endpoint) ? AnthropicBase : target.Endpoint).TrimEnd('/');
            request = new HttpRequestMessage(HttpMethod.Get, $"{root}/v1/models?limit=100");
            request.Headers.Add("x-api-key", target.ApiKey ?? "");
            request.Headers.Add("anthropic-version", "2023-06-01");
        }
        else
        {
            request = new HttpRequestMessage(HttpMethod.Get, $"{Base(target)}/models");
            if (!string.IsNullOrEmpty(target.ApiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.ApiKey);
            }
        }

        try
        {
            using (request)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var response = await http.CreateClient("ai").SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode)
                {
                    return new AiKeyCheck(ProblemOf(response.StatusCode), []);
                }

                // The key works even when the list can't be read; the web app then asks for the model by name.
                try
                {
                    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
                    return new AiKeyCheck(null, ChatModels(json.RootElement, target.Kind));
                }
                catch (JsonException)
                {
                    return new AiKeyCheck(null, []);
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new AiKeyCheck(AiKeyProblem.Unreachable, []);
        }
    }

    /// <summary>
    /// 401/403 mean the key itself was refused. Rate limits, timeouts and server errors say nothing about the key, so
    /// they are "couldn't reach, try again"; anything else (e.g. 404 from a wrong endpoint) is a failed check.
    /// </summary>
    public static AiKeyProblem ProblemOf(System.Net.HttpStatusCode status) => (int)status switch
    {
        401 or 403 => AiKeyProblem.Rejected,
        408 or 429 or >= 500 => AiKeyProblem.Unreachable,
        _ => AiKeyProblem.Failed,
    };

    /// <summary>Names in a model listing that do something other than chat (embeddings, speech, images, video).</summary>
    private static readonly string[] NotChat = ["embed", "tts", "whisper", "transcribe", "dall-e", "image", "imagen", "veo", "moderation", "realtime", "audio"];

    /// <summary>
    /// The chat models in a { "data": [{ "id": … }] } listing (Anthropic's and the OpenAI shape alike). Gemini's
    /// OpenAI-compatible listing may prefix ids with "models/"; its chat endpoint takes the bare name.
    /// </summary>
    public static IReadOnlyList<string> ChatModels(JsonElement root, AiProviderKind kind)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ids = data.EnumerateArray()
            .Select(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : "")
            .Select(id => id.StartsWith("models/", StringComparison.Ordinal) ? id["models/".Length..] : id)
            .Where(id => id.Length is > 0 and <= 200 && !NotChat.Any(n => id.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.Ordinal);
        // Anthropic lists newest first, which is the useful order; other vendors' order means nothing, so sort by name.
        return kind == AiProviderKind.Anthropic ? [.. ids] : [.. ids.Order(StringComparer.Ordinal)];
    }

    private static async Task<AiChatResult> AnthropicChatAsync(AiTarget target, AiChatRequest request, CancellationToken ct)
    {
        var client = new AnthropicClient { ApiKey = target.ApiKey };
        if (!string.IsNullOrWhiteSpace(target.Endpoint))
        {
            client = new AnthropicClient { ApiKey = target.ApiKey, BaseUrl = target.Endpoint };
        }

        var create = new MessageCreateParams
        {
            Model = target.Model,
            MaxTokens = request.MaxTokens,
            System = request.System,
            Messages = [.. request.Messages.Select(m => m.Role == "assistant"
                ? (MessageParam)new AssistantMessageParam { Content = m.Text }
                : new UserMessageParam { Content = m.Text })],
        };
        if (request.Effort is { } effort)
        {
            create = create with { OutputConfig = new OutputConfig { Effort = effort switch { "low" => Effort.Low, "high" => Effort.High, _ => Effort.Medium } } };
        }

        var message = await client.Messages.Create(create, cancellationToken: ct);

        var text = string.Concat(message.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
        return new AiChatResult(
            text,
            (int)message.Usage.InputTokens,
            (int)message.Usage.OutputTokens,
            (int)(message.Usage.CacheReadInputTokens ?? 0),
            message.StopReason == StopReason.Refusal);
    }

    private HttpClient Client(AiTarget target)
    {
        var client = http.CreateClient("ai");
        if (!string.IsNullOrEmpty(target.ApiKey))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", target.ApiKey);
        }

        return client;
    }

    private static string Base(AiTarget target) => (string.IsNullOrWhiteSpace(target.Endpoint) ? OpenAiBase : target.Endpoint).TrimEnd('/');

    private async Task<AiChatResult> OpenAiChatAsync(AiTarget target, AiChatRequest request, CancellationToken ct)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.System } };
        foreach (var m in request.Messages)
        {
            messages.Add(new JsonObject { ["role"] = m.Role == "assistant" ? "assistant" : "user", ["content"] = m.Text });
        }

        var body = new JsonObject { ["model"] = target.Model, ["messages"] = messages, ["max_completion_tokens"] = request.MaxTokens };
        using var response = await Client(target).PostAsJsonAsync($"{Base(target)}/chat/completions", body, ct);
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = json.RootElement;
        var choice = root.GetProperty("choices")[0];
        var text = choice.GetProperty("message").TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "";
        var refused = choice.GetProperty("message").TryGetProperty("refusal", out var r) && r.ValueKind == JsonValueKind.String;
        var (input, output, cached) = Usage(root);
        return new AiChatResult(text, input - cached, output, cached, refused);
    }

    private async Task<AiEmbedResult> OpenAiEmbedAsync(AiTarget target, IReadOnlyList<string> inputs, CancellationToken ct)
    {
        var body = new JsonObject { ["model"] = target.Model, ["input"] = new JsonArray([.. inputs.Select(i => (JsonNode)i)]) };
        using var response = await Client(target).PostAsJsonAsync($"{Base(target)}/embeddings", body, ct);
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var vectors = json.RootElement.GetProperty("data").EnumerateArray()
            .OrderBy(d => d.TryGetProperty("index", out var i) ? i.GetInt32() : 0)
            .Select(d => d.GetProperty("embedding").EnumerateArray().Select(v => v.GetSingle()).ToArray())
            .ToList();
        return new AiEmbedResult(vectors, Usage(json.RootElement).Input);
    }

    private static (int Input, int Output, int Cached) Usage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return (0, 0, 0);
        }

        int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        var cached = usage.TryGetProperty("prompt_tokens_details", out var d) && d.ValueKind == JsonValueKind.Object ? Int(d, "cached_tokens") : 0;
        return (Int(usage, "prompt_tokens"), Int(usage, "completion_tokens"), cached);
    }
}
