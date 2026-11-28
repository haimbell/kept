using Kept.Core.Access;
using Kept.Core.Ai;
using Kept.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;

namespace Kept.Infrastructure.Persistence.Configurations;

/// <summary>
/// Search, AI budgets and the MCP call log (slice D). The Agent migration also creates, by SQL:
/// the unaccent, pg_trgm and vector extensions, the immutable <c>kept_unaccent(text)</c> wrapper the generated
/// <c>tsv</c> column needs, a trigram index on the text, and the unmapped <c>embedding vector</c> column.
/// </summary>
internal sealed class SearchDocumentConfiguration : IEntityTypeConfiguration<SearchDocument>
{
    /// <summary>Full-text across languages: the <c>simple</c> configuration (no stemming) on unaccented text.</summary>
    public const string TsvSql =
        "setweight(to_tsvector('simple'::regconfig, kept_unaccent(coalesce(title, ''))), 'A') || " +
        "setweight(to_tsvector('simple'::regconfig, kept_unaccent(coalesce(body, ''))), 'B') || " +
        "setweight(to_tsvector('simple'::regconfig, kept_unaccent(coalesce(terms, ''))), 'C')";

    public void Configure(EntityTypeBuilder<SearchDocument> d)
    {
        d.OrgTable("search_documents");
        d.Property(x => x.Language).HasMaxLength(8);
        d.Property(x => x.Title).HasMaxLength(1000);
        d.Property(x => x.Body).HasMaxLength(20_000);
        d.Property(x => x.Terms).HasMaxLength(20_000);
        d.Property<NpgsqlTsVector>("Tsv").HasColumnName("tsv").HasComputedColumnSql(TsvSql, stored: true);
        d.HasIndex("Tsv").HasMethod("GIN");
        d.HasIndex(x => new { x.EntityType, x.EntityId }).IsUnique();
        d.HasIndex(x => new { x.OrgId, x.EntityType });
    }
}

internal sealed class AiSettingsConfiguration : IEntityTypeConfiguration<AiSettings>
{
    public void Configure(EntityTypeBuilder<AiSettings> s)
    {
        s.OrgTable("ai_settings");
        s.HasIndex(x => x.OrgId).IsUnique();
        s.Property(x => x.PerUserMonthlyBudget).HasPrecision(12, 2);
        s.OwnsMany(x => x.FeatureModels, f =>
        {
            f.ToJson();
            f.Property(x => x.Feature).HasMaxLength(60);
            f.Property(x => x.Model).HasMaxLength(200);
        });
    }
}

internal sealed class AiBudgetAlertConfiguration : IEntityTypeConfiguration<AiBudgetAlert>
{
    public void Configure(EntityTypeBuilder<AiBudgetAlert> a)
    {
        a.OrgTable("ai_budget_alerts");
        a.Property(x => x.Spent).HasPrecision(14, 6);
        a.Property(x => x.Budget).HasPrecision(12, 2);
        // One alert per threshold per month, for the org (user null) or a person.
        a.HasIndex(x => new { x.OrgId, x.Month, x.UserId, x.Percent }).IsUnique().AreNullsDistinct(false);
        a.User(x => x.UserId);
    }
}

internal sealed class McpCallConfiguration : IEntityTypeConfiguration<McpCall>
{
    public void Configure(EntityTypeBuilder<McpCall> c)
    {
        c.OrgTable("mcp_calls");
        c.Property(x => x.ClientName).HasMaxLength(200);
        c.Property(x => x.Tool).HasMaxLength(100);
        c.HasIndex(x => new { x.OrgId, x.At });
        c.HasIndex(x => new { x.UserId, x.At });
        c.User(x => x.UserId);
    }
}
