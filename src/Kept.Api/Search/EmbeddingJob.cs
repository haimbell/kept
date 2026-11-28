using System.Globalization;
using Kept.Api.Ai;
using Kept.Core.Ai;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Search;

public sealed class SearchOptions
{
    public const string Section = "Kept:Search";

    /// <summary>How often the embedding job looks for changed items. 0 turns it off.</summary>
    public int EmbedIntervalSeconds { get; set; } = 60;

    public int EmbedBatchSize { get; set; } = 64;
}

/// <summary>
/// Embeds search documents whose text changed, for orgs with an embedding provider (an OpenAI-compatible provider with
/// the "embedding" feature, e.g. bge-m3 on Ollama). Items are re-embedded only when their text changes, and every batch
/// is metered through <see cref="AiGateway"/>. Orgs without one search on full-text alone.
/// </summary>
public sealed class EmbeddingJob(IServiceScopeFactory scopes, Microsoft.Extensions.Options.IOptions<SearchOptions> options, ILogger<EmbeddingJob> log)
    : BackgroundService
{
    public static string Literal(float[] vector) => "[" + string.Join(',', vector.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.EmbedIntervalSeconds;
        if (interval <= 0)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Embedding pass failed");
            }
        }
    }

    /// <summary>One pass over every org with an embedding provider. Returns how many items were embedded.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        List<Guid> orgs;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
            // Cross-org on purpose: which orgs have an embedding provider at all.
            orgs = await db.AiProviders.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                .Where(p => p.Enabled && p.Kind != AiProviderKind.Anthropic && p.EnabledFeatures.Contains(AiFeatures.Embedding))
                .Select(p => p.OrgId).Distinct().ToListAsync(ct);
        }

        var total = 0;
        foreach (var org in orgs)
        {
            await using var scope = scopes.CreateAsyncScope();
            using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(org))
            {
                total += await EmbedOrgAsync(scope.ServiceProvider, ct);
            }
        }

        return total;
    }

    private async Task<int> EmbedOrgAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<KeptDbContext>();
        var ai = services.GetRequiredService<AiGateway>();
        var docs = await db.SearchDocuments.Where(d => d.EmbeddingStale).OrderBy(d => d.UpdatedAt).Take(options.Value.EmbedBatchSize).ToListAsync(ct);
        if (docs.Count == 0)
        {
            return 0;
        }

        var result = await ai.EmbedAsync(new AiCall(AiFeatures.Embedding, null), [.. docs.Select(d => SearchText.Join(d.Title, d.Body))], ct);
        if (!result.Ok || result.Value!.Vectors.Count != docs.Count)
        {
            return 0;
        }

        for (var i = 0; i < docs.Count; i++)
        {
            var literal = Literal(result.Value.Vectors[i]);
            var id = docs[i].Id;
            var updatedAt = docs[i].UpdatedAt;
            // Only if the text didn't change meanwhile.
            await db.Database.ExecuteSqlAsync(
                $"UPDATE search_documents SET embedding = CAST({literal} AS vector), embedding_model = {result.Model}, embedding_stale = false WHERE id = {id} AND updated_at = {updatedAt}", ct);
        }

        return docs.Count;
    }
}
