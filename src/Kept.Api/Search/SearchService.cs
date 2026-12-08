using System.Data.Common;
using System.Globalization;
using Kept.Api.Ai;
using Kept.Api.Platform;
using Kept.Core.Ai;
using Kept.Core.Planning;
using Kept.Core.Search;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Kept.Api.Search;

/// <summary>
/// One result. Fields depend on the type: tasks and goals carry their owner, date and status; linked items their
/// provider, state and URL (marked <see cref="External"/>: the title was written outside Kept); plan history the
/// reason and the task it belongs to.
/// </summary>
public sealed record SearchHitDto(
    string Type, Guid Id, string Title, string Language, double Score,
    string? Owner = null, DateTimeOffset? At = null, string? Status = null, string? Provider = null, string? ExternalId = null,
    string? Url = null, bool External = false, string? Reason = null, Guid? TaskId = null, string? Detail = null);

public sealed record SearchResultDto(string Query, bool Semantic, IReadOnlyList<SearchHitDto> Hits);

/// <summary>
/// Hybrid search over <see cref="SearchDocument"/>, served from Postgres alone: full-text (<c>simple</c> configuration on
/// unaccented text, prefix matching, Hebrew prefix variants), trigram word similarity for partial words, and pgvector
/// similarity when an embedding provider is configured; merged with reciprocal rank fusion. Every candidate is checked
/// against the same visibility rules as the web app (TaskAccess) inside the query, before ranking.
/// </summary>
public sealed class SearchService(KeptDbContext db, AiGateway ai)
{
    public const int MaxLimit = 50;

    private const string Sql = """
        WITH visible AS (
          SELECT d.id, d.entity_type, d.entity_id, d.title, d.body, d.language, d.tsv
          FROM search_documents d
          WHERE d.org_id = @org AND (@type::text IS NULL OR d.entity_type = @type::text) AND (
            (d.entity_type = 'Task' AND EXISTS (SELECT 1 FROM work_items w WHERE w.id = d.entity_id AND w.org_id = @org
               AND (@owner::uuid IS NULL AND (@mgr OR w.owner_id = @me OR w.owner_id IS NULL) AND (NOT w.private OR w.owner_id = @me)
                 OR w.owner_id = @owner::uuid AND NOT w.private)))
            OR (d.entity_type = 'Goal' AND EXISTS (SELECT 1 FROM goals g WHERE g.id = d.entity_id AND g.org_id = @org
               AND (@mgr OR g.owner_id = @me OR g.assignee_id = @me)))
            OR (d.entity_type = 'Policy' AND @mgr AND EXISTS (SELECT 1 FROM response_policies p WHERE p.id = d.entity_id AND p.org_id = @org))
            OR (d.entity_type = 'Person' AND EXISTS (SELECT 1 FROM "AspNetUsers" u WHERE u.id = d.entity_id AND u.org_id = @org))
            OR (d.entity_type = 'ExternalItem' AND EXISTS (SELECT 1 FROM external_items x WHERE x.id = d.entity_id AND x.org_id = @org) AND (@mgr
               OR NOT EXISTS (SELECT 1 FROM work_items w WHERE w.external_item_id = d.entity_id AND w.org_id = @org)
               OR EXISTS (SELECT 1 FROM work_items w WHERE w.external_item_id = d.entity_id AND w.org_id = @org AND (w.owner_id = @me OR w.owner_id IS NULL))))
              AND NOT EXISTS (SELECT 1 FROM work_items w WHERE w.external_item_id = d.entity_id AND w.org_id = @org AND w.private AND w.owner_id IS DISTINCT FROM @me)
            OR (d.entity_type = 'PlanEvent' AND EXISTS (SELECT 1 FROM plan_events e JOIN work_items w ON w.id = e.work_item_id
               WHERE e.id = d.entity_id AND e.org_id = @org AND (@mgr OR w.owner_id = @me OR w.owner_id IS NULL) AND (NOT w.private OR w.owner_id = @me)))
          )
        ),
        fts AS (
          SELECT v.id, row_number() OVER (ORDER BY ts_rank(v.tsv, q.query) DESC, v.id) AS r
          FROM visible v, (SELECT to_tsquery('simple'::regconfig, kept_unaccent(@tsq)) AS query) q
          WHERE @tsq::text IS NOT NULL AND v.tsv @@ q.query
          ORDER BY r LIMIT 100
        ),
        trgm AS (
          SELECT v.id, row_number() OVER (ORDER BY word_similarity(kept_unaccent(@q), kept_unaccent(v.title)) DESC, word_similarity(kept_unaccent(@q), kept_unaccent(v.title || ' ' || v.body)) DESC, v.id) AS r
          FROM visible v
          WHERE length(@q) >= 3 AND word_similarity(kept_unaccent(@q), kept_unaccent(v.title || ' ' || v.body)) >= 0.5
          ORDER BY r LIMIT 100
        ),
        sem AS (
          SELECT d.id, row_number() OVER (ORDER BY d.embedding <=> CAST(@emb AS vector), d.id) AS r
          FROM search_documents d JOIN visible v ON v.id = d.id
          WHERE @emb::text IS NOT NULL AND d.embedding IS NOT NULL AND d.embedding_model = @model
            AND d.embedding <=> CAST(@emb AS vector) < 0.6
          ORDER BY r LIMIT 100
        ),
        fused AS (
          SELECT id, sum(1.0 / (60 + r)) AS score
          FROM (SELECT id, r / 2.0 AS r FROM fts UNION ALL SELECT id, r FROM trgm UNION ALL SELECT id, r FROM sem) x
          GROUP BY id
        )
        SELECT v.entity_type, v.entity_id, v.title, v.language, f.score::float8
        FROM fused f JOIN visible v ON v.id = f.id
        ORDER BY f.score DESC, v.title
        LIMIT @limit
        """;

    public static SearchEntity? ParseType(string? type) => type?.ToLowerInvariant() switch
    {
        null or "" or "all" => null,
        "task" or "tasks" => SearchEntity.Task,
        "goal" or "goals" => SearchEntity.Goal,
        "policy" or "policies" => SearchEntity.Policy,
        "person" or "people" => SearchEntity.Person,
        "ticket" or "tickets" or "external" or "externalitem" or "linked" => SearchEntity.ExternalItem,
        "history" or "planevent" or "plan-history" => SearchEntity.PlanEvent,
        _ => throw new ArgumentException("Unknown type.", nameof(type)),
    };

    public static string TypeName(SearchEntity e) => e switch
    {
        SearchEntity.Task => "task",
        SearchEntity.Goal => "goal",
        SearchEntity.Policy => "policy",
        SearchEntity.Person => "person",
        SearchEntity.ExternalItem => "ticket",
        _ => "history",
    };

    public async Task<SearchResultDto> SearchAsync(Actor me, string query, SearchEntity? type, int limit = 20, CancellationToken ct = default)
    {
        var (q, semantic, rows) = await RankAsync(me, query, type, null, limit, ct);
        return new SearchResultDto(q, semantic, await DescribeAsync(me, rows, ct));
    }

    /// <summary>
    /// One person's tasks matching the query, best first, for their manager (Person screen): any source, any week, never
    /// private work, whoever is asking. The caller checks the viewer may see this person.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> PersonTasksAsync(Actor me, Guid ownerId, string query, int limit = 20, CancellationToken ct = default) =>
        [.. (await RankAsync(me, query, SearchEntity.Task, ownerId, limit, ct)).Rows.Select(r => r.Id)];

    private async Task<(string Query, bool Semantic, List<(SearchEntity Type, Guid Id, string Title, string Language, double Score)> Rows)> RankAsync(
        Actor me, string query, SearchEntity? type, Guid? owner, int limit, CancellationToken ct)
    {
        query = (query ?? "").Trim();
        if (query.Length > 200)
        {
            query = query[..200];
        }

        var tsq = SearchText.TsQuery(query);
        if (tsq is null && query.Length < 3)
        {
            return (query, false, []);
        }

        // Semantic search only when an embedding provider is set up; the query embedding is metered like any call.
        string? embedding = null;
        string? model = null;
        if (await ai.RouteAsync(AiFeatures.Embedding, ct) is not null)
        {
            var result = await ai.EmbedAsync(new AiCall(AiFeatures.Embedding, me.Id), [query], ct);
            if (result is { Ok: true, Value.Vectors.Count: > 0 })
            {
                embedding = EmbeddingJob.Literal(result.Value.Vectors[0]);
                model = result.Model;
            }
        }

        var rows = new List<(SearchEntity Type, Guid Id, string Title, string Language, double Score)>();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            await using var command = new NpgsqlCommand(Sql, connection);
            command.Parameters.Add(new NpgsqlParameter("org", NpgsqlDbType.Uuid) { Value = me.OrgId });
            command.Parameters.Add(new NpgsqlParameter("me", NpgsqlDbType.Uuid) { Value = me.Id });
            command.Parameters.Add(new NpgsqlParameter("mgr", NpgsqlDbType.Boolean) { Value = me.IsManager });
            command.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Uuid) { Value = (object?)owner ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("type", NpgsqlDbType.Text) { Value = (object?)type?.ToString() ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("tsq", NpgsqlDbType.Text) { Value = (object?)tsq ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = query });
            command.Parameters.Add(new NpgsqlParameter("emb", NpgsqlDbType.Text) { Value = (object?)embedding ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("model", NpgsqlDbType.Text) { Value = (object?)model ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = Math.Clamp(limit, 1, MaxLimit) });
            await using DbDataReader reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((Enum.Parse<SearchEntity>(reader.GetString(0)), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetDouble(4)));
            }
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }

        return (query, embedding is not null, rows);
    }

    private async Task<List<SearchHitDto>> DescribeAsync(Actor me, List<(SearchEntity Type, Guid Id, string Title, string Language, double Score)> rows, CancellationToken ct)
    {
        Guid[] Ids(SearchEntity t) => [.. rows.Where(r => r.Type == t).Select(r => r.Id)];
        var taskIds = Ids(SearchEntity.Task);
        var tasks = await db.WorkItems.AsNoTracking().Where(w => taskIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);
        var goalIds = Ids(SearchEntity.Goal);
        var goals = await db.Goals.AsNoTracking().Where(g => goalIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, ct);
        var goalSteps = await db.WorkItems.AsNoTracking().Where(w => w.GoalId != null && goalIds.Contains(w.GoalId.Value))
            .GroupBy(w => w.GoalId!.Value).Select(g => new { g.Key, Done = g.Count(w => w.Status == WorkStatus.Done), All = g.Count() })
            .ToDictionaryAsync(g => g.Key, ct);
        var policyIds = Ids(SearchEntity.Policy);
        var policies = await db.ResponsePolicies.AsNoTracking().Where(p => policyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var personIds = Ids(SearchEntity.Person);
        var externalIds = Ids(SearchEntity.ExternalItem);
        var externals = await db.ExternalItems.AsNoTracking().Where(x => externalIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var plannedFor = await db.WorkItems.AsNoTracking().Where(w => w.ExternalItemId != null && externalIds.Contains(w.ExternalItemId.Value) && w.Status == WorkStatus.Open)
            .Select(w => new { External = w.ExternalItemId!.Value, w.Id }).ToListAsync(ct);
        var plannedTaskIds = plannedFor.Select(p => p.Id).ToList();
        var nextBlocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId != null && plannedTaskIds.Contains(b.WorkItemId.Value) && b.End > DateTimeOffset.UtcNow)
            .GroupBy(b => b.WorkItemId!.Value).Select(g => new { g.Key, Start = g.Min(b => b.Start) }).ToDictionaryAsync(g => g.Key, g => g.Start, ct);
        var eventIds = Ids(SearchEntity.PlanEvent);
        var events = await db.PlanEvents.AsNoTracking().Where(e => eventIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);

        var peopleIds = tasks.Values.Select(t => t.OwnerId).Concat(goals.Values.Select(g => (Guid?)g.OwnerId)).Concat(events.Values.Select(e => e.ActorId))
            .OfType<Guid>().Concat(personIds).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => u.OrgId == me.OrgId && peopleIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.Email, u.JobRole }).ToDictionaryAsync(u => u.Id, ct);
        string? Name(Guid? id) => id is { } i && people.TryGetValue(i, out var p) ? p.DisplayName : null;

        var hits = new List<SearchHitDto>();
        foreach (var r in rows)
        {
            var type = TypeName(r.Type);
            SearchHitDto? hit = r.Type switch
            {
                SearchEntity.Task when tasks.TryGetValue(r.Id, out var t) =>
                    new(type, t.Id, t.Title, r.Language, r.Score, Name(t.OwnerId), t.DeadlineAt ?? t.TargetAt, StatusOf(t), TaskId: t.Id),
                SearchEntity.Goal when goals.TryGetValue(r.Id, out var g) =>
                    new(type, g.Id, g.Title, r.Language, r.Score, Name(g.OwnerId), g.DueAt, g.Status.ToString().ToLowerInvariant(),
                        Detail: goalSteps.TryGetValue(g.Id, out var s) ? $"{s.Done}/{s.All}" : null),
                SearchEntity.Policy when policies.TryGetValue(r.Id, out var p) =>
                    new(type, p.Id, p.Name, r.Language, r.Score, Status: p.Status.ToString().ToLowerInvariant(), Provider: p.Source.ToString().ToLowerInvariant(),
                        Detail: p.ClientTier),
                SearchEntity.Person when people.TryGetValue(r.Id, out var u) =>
                    new(type, u.Id, u.DisplayName, r.Language, r.Score, Detail: u.JobRole, Reason: u.Email),
                SearchEntity.ExternalItem when externals.TryGetValue(r.Id, out var x) =>
                    new(type, x.Id, SearchText.Join(x.ExternalId, x.Title), r.Language, r.Score, Status: x.State, Provider: x.Provider, ExternalId: x.ExternalId,
                        Url: x.Url, External: true,
                        At: plannedFor.Where(p => p.External == x.Id).Select(p => nextBlocks.TryGetValue(p.Id, out var at) ? at : (DateTimeOffset?)null).Min(),
                        TaskId: plannedFor.FirstOrDefault(p => p.External == x.Id)?.Id),
                SearchEntity.PlanEvent when events.TryGetValue(r.Id, out var e) =>
                    new(type, e.Id, r.Title, r.Language, r.Score, Name(e.ActorId), e.At, e.Kind.ToString().ToLowerInvariant(), Reason: e.Reason, TaskId: e.WorkItemId),
                _ => null,
            };
            if (hit is not null)
            {
                hits.Add(hit);
            }
        }

        return hits;
    }

    private static string StatusOf(WorkItem t) => t.Status switch
    {
        WorkStatus.Done => "done",
        WorkStatus.Dropped => "dropped",
        WorkStatus.Waiting => "waiting",
        _ when t.OwnerId is null => "unassigned",
        _ => "open",
    };

    public static string Format(DateTimeOffset at, TimeZoneInfo zone, CultureInfo culture) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("ddd d MMM", culture);
}
