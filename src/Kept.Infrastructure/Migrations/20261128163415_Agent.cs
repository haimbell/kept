using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128163415_Agent : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Search (hand-written, keep when regenerating): extensions, and an IMMUTABLE unaccent wrapper so the
        // generated tsv column may use it (unaccent itself is only STABLE).
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS unaccent;");
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS vector;");
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION kept_unaccent(text) RETURNS text
            LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
            AS $$ SELECT public.unaccent('public.unaccent'::regdictionary, $1) $$;
            """);

        migrationBuilder.AddColumn<string>(
            name: "refresh_token_hash",
            table: "mcp_clients",
            type: "character(64)",
            fixedLength: true,
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ai_budget_alerts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                month = table.Column<DateOnly>(type: "date", nullable: false),
                percent = table.Column<int>(type: "integer", nullable: false),
                spent = table.Column<decimal>(type: "numeric(14,6)", precision: 14, scale: 6, nullable: false),
                budget = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                dismissed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_ai_budget_alerts", x => x.id);
                table.ForeignKey(
                    name: "fk_ai_budget_alerts_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_ai_budget_alerts_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ai_settings",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                per_user_monthly_budget = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                alert_percent = table.Column<int>(type: "integer", nullable: false),
                at_limit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                keep_text_out_of_prompts = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                feature_models = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_ai_settings", x => x.id);
                table.ForeignKey(
                    name: "fk_ai_settings_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "mcp_calls",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                client_id = table.Column<Guid>(type: "uuid", nullable: true),
                client_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                tool = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                write = table.Column<bool>(type: "boolean", nullable: false),
                ok = table.Column<bool>(type: "boolean", nullable: false),
                response_tokens = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_mcp_calls", x => x.id);
                table.ForeignKey(
                    name: "fk_mcp_calls_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_mcp_calls_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "search_documents",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                entity_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                language = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                title = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                body = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                terms = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                embedding_stale = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tsv = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: true, computedColumnSql: "setweight(to_tsvector('simple'::regconfig, kept_unaccent(coalesce(title, ''))), 'A') || setweight(to_tsvector('simple'::regconfig, kept_unaccent(coalesce(body, ''))), 'B') || setweight(to_tsvector('simple'::regconfig, kept_unaccent(coalesce(terms, ''))), 'C')", stored: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_search_documents", x => x.id);
                table.ForeignKey(
                    name: "fk_search_documents_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        // Hand-written: the embedding column is not in the EF model (no pgvector mapping without the plugin); only the
        // embedding job and the search query touch it, by SQL. No fixed dimension: rows are compared per model.
        migrationBuilder.Sql("ALTER TABLE search_documents ADD COLUMN embedding vector NULL;");
        migrationBuilder.Sql("ALTER TABLE search_documents ADD COLUMN embedding_model varchar(200) NULL;");

        migrationBuilder.CreateIndex(
            name: "ix_mcp_clients_refresh_token_hash",
            table: "mcp_clients",
            column: "refresh_token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_ai_budget_alerts_org_id_month_user_id_percent",
            table: "ai_budget_alerts",
            columns: new[] { "org_id", "month", "user_id", "percent" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_ai_budget_alerts_user_id",
            table: "ai_budget_alerts",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_ai_settings_org_id",
            table: "ai_settings",
            column: "org_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_mcp_calls_org_id_at",
            table: "mcp_calls",
            columns: new[] { "org_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_mcp_calls_user_id_at",
            table: "mcp_calls",
            columns: new[] { "user_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_search_documents_entity_type_entity_id",
            table: "search_documents",
            columns: new[] { "entity_type", "entity_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_search_documents_org_id_entity_type",
            table: "search_documents",
            columns: new[] { "org_id", "entity_type" });

        migrationBuilder.CreateIndex(
            name: "ix_search_documents_tsv",
            table: "search_documents",
            column: "tsv")
            .Annotation("Npgsql:IndexMethod", "GIN");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ai_budget_alerts");

        migrationBuilder.DropTable(
            name: "ai_settings");

        migrationBuilder.DropTable(
            name: "mcp_calls");

        migrationBuilder.DropTable(
            name: "search_documents");

        migrationBuilder.DropIndex(
            name: "ix_mcp_clients_refresh_token_hash",
            table: "mcp_clients");

        migrationBuilder.DropColumn(
            name: "refresh_token_hash",
            table: "mcp_clients");

        migrationBuilder.Sql("DROP FUNCTION IF EXISTS kept_unaccent(text);");
    }
}
