using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128154649_Foundation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_work_items_priority",
            table: "work_items");

        migrationBuilder.RenameColumn(
            name: "priority",
            table: "work_items",
            newName: "rank");

        // Hand-edited (keep when regenerating): due_at was the deadline, and priority 1–10 becomes rank 0–100.
        migrationBuilder.RenameColumn(
            name: "due_at",
            table: "work_items",
            newName: "deadline_at");

        migrationBuilder.Sql("UPDATE work_items SET rank = LEAST(100, rank * 10);");
        migrationBuilder.Sql("UPDATE work_items SET effort_seconds = NULL WHERE effort_seconds = 0;");

        migrationBuilder.AlterColumn<string>(
            name: "status",
            table: "work_items",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(20)",
            oldMaxLength: 20);

        migrationBuilder.AlterColumn<int>(
            name: "effort_seconds",
            table: "work_items",
            type: "integer",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "integer");

        migrationBuilder.AddColumn<Guid>(
            name: "context_id",
            table: "work_items",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "target_at",
            table: "work_items",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<List<Guid>>(
            name: "depends_on",
            table: "work_items",
            type: "uuid[]",
            nullable: false,
            defaultValueSql: "'{}'");

        migrationBuilder.AddColumn<Guid>(
            name: "external_item_id",
            table: "work_items",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "goal_id",
            table: "work_items",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "hint_effort_seconds",
            table: "work_items",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "horizon",
            table: "work_items",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "ThisWeek");

        migrationBuilder.AddColumn<int>(
            name: "manager_effort_seconds",
            table: "work_items",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "min_block_minutes",
            table: "work_items",
            type: "integer",
            nullable: false,
            defaultValue: 15);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "not_before",
            table: "work_items",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "rank_pinned",
            table: "work_items",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "recurring_work_id",
            table: "work_items",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "splittable",
            table: "work_items",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "time_class",
            table: "work_items",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Flexible");

        migrationBuilder.AddColumn<Guid>(
            name: "trigger_event_id",
            table: "work_items",
            type: "uuid",
            nullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "work_item_id",
            table: "plan_events",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AlterColumn<string>(
            name: "kind",
            table: "plan_events",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(20)",
            oldMaxLength: 20);

        migrationBuilder.AddColumn<string>(
            name: "after",
            table: "plan_events",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "before",
            table: "plan_events",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "cause_work_item_id",
            table: "plan_events",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "recurring_work_id",
            table: "plan_events",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "user_id",
            table: "plan_events",
            type: "uuid",
            nullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "mode",
            table: "organisations",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(20)",
            oldMaxLength: 20);

        migrationBuilder.AddColumn<string>(
            name: "business_hours",
            table: "organisations",
            type: "jsonb",
            nullable: true,
            defaultValueSql: "'[]'");

        migrationBuilder.AddColumn<int>(
            name: "default_switch_cost_minutes",
            table: "organisations",
            type: "integer",
            nullable: false,
            defaultValue: 10);

        migrationBuilder.AddColumn<decimal>(
            name: "monthly_ai_budget",
            table: "organisations",
            type: "numeric(12,2)",
            precision: 12,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "backup_user_id",
            table: "AspNetUsers",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "job_role",
            table: "AspNetUsers",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ai_providers",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                endpoint = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                models = table.Column<List<string>>(type: "text[]", nullable: false),
                api_key_ciphertext = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                enabled_features = table.Column<List<string>>(type: "text[]", nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                prices = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_ai_providers", x => x.id);
                table.ForeignKey(
                    name: "fk_ai_providers_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "client_tier_rules",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                pattern = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                tier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                crm_override_field = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_client_tier_rules", x => x.id);
                table.ForeignKey(
                    name: "fk_client_tier_rules_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "commitments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                committed_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                estimate_seconds = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_commitments", x => x.id);
                table.ForeignKey(
                    name: "fk_commitments_asp_net_users_committed_by_id",
                    column: x => x.committed_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_commitments_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_commitments_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "connections",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                connected_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                credentials_ciphertext = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                sync_cursor = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                connected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_connections", x => x.id);
                table.CheckConstraint("ck_connections_scope", "(scope = 'User') = (user_id IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_connections_asp_net_users_connected_by_id",
                    column: x => x.connected_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_connections_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_connections_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "contexts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                switch_cost_minutes = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contexts", x => x.id);
                table.CheckConstraint("ck_contexts_switch", "switch_cost_minutes BETWEEN 0 AND 120");
                table.ForeignKey(
                    name: "fk_contexts_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "external_identities",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                external_user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                login = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                confirmed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_external_identities", x => x.id);
                table.ForeignKey(
                    name: "fk_external_identities_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_external_identities_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "goals",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                notes = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                assignee_id = table.Column<Guid>(type: "uuid", nullable: true),
                parent_goal_id = table.Column<Guid>(type: "uuid", nullable: true),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                horizon = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                rank = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                tags = table.Column<List<string>>(type: "text[]", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_goals", x => x.id);
                table.CheckConstraint("ck_goals_rank", "rank BETWEEN 0 AND 100");
                table.ForeignKey(
                    name: "fk_goals_asp_net_users_assignee_id",
                    column: x => x.assignee_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_goals_asp_net_users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_goals_goals_parent_goal_id",
                    column: x => x.parent_goal_id,
                    principalTable: "goals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_goals_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "mcp_clients",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                client_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                redirect_uris = table.Column<List<string>>(type: "text[]", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                scopes = table.Column<List<string>>(type: "text[]", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_mcp_clients", x => x.id);
                table.ForeignKey(
                    name: "fk_mcp_clients_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_mcp_clients_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "personal_access_tokens",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                token_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                prefix = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                scopes = table.Column<List<string>>(type: "text[]", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_personal_access_tokens", x => x.id);
                table.ForeignKey(
                    name: "fk_personal_access_tokens_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_personal_access_tokens_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "teams",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                manager_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_teams", x => x.id);
                table.ForeignKey(
                    name: "fk_teams_asp_net_users_manager_id",
                    column: x => x.manager_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_teams_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "working_hours",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                periods = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_working_hours", x => x.id);
                table.ForeignKey(
                    name: "fk_working_hours_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_working_hours_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "calendar_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                external_id = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                all_day = table.Column<bool>(type: "boolean", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                @fixed = table.Column<bool>(name: "fixed", type: "boolean", nullable: false),
                audience = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                lateness = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_calendar_events", x => x.id);
                table.CheckConstraint("ck_calendar_events_times", "\"end\" > start");
                table.ForeignKey(
                    name: "fk_calendar_events_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_calendar_events_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_calendar_events_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "external_items",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                provider = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_external_items", x => x.id);
                table.ForeignKey(
                    name: "fk_external_items_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_external_items_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "recurring_work",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                cadence = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                min_minutes = table.Column<int>(type: "integer", nullable: false),
                target_minutes = table.Column<int>(type: "integer", nullable: false),
                max_minutes = table.Column<int>(type: "integer", nullable: false),
                horizon = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                rank = table.Column<int>(type: "integer", nullable: false),
                context_id = table.Column<Guid>(type: "uuid", nullable: true),
                min_block_minutes = table.Column<int>(type: "integer", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                tags = table.Column<List<string>>(type: "text[]", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_recurring_work", x => x.id);
                table.CheckConstraint("ck_recurring_work_budget", "min_minutes >= 0 AND min_minutes <= target_minutes AND target_minutes <= max_minutes");
                table.CheckConstraint("ck_recurring_work_rank", "rank BETWEEN 0 AND 100");
                table.ForeignKey(
                    name: "fk_recurring_work_asp_net_users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_recurring_work_contexts_context_id",
                    column: x => x.context_id,
                    principalTable: "contexts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_recurring_work_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "response_policies",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                client_tier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                check_wording = table.Column<bool>(type: "boolean", nullable: false),
                assignment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                named_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                eligible_role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                eligible_user_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                backup_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                target_minutes = table.Column<int>(type: "integer", nullable: false),
                deadline_minutes = table.Column<int>(type: "integer", nullable: false),
                clock = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                task_effort_seconds = table.Column<int>(type: "integer", nullable: true),
                task_min_block_minutes = table.Column<int>(type: "integer", nullable: false),
                task_context_id = table.Column<Guid>(type: "uuid", nullable: true),
                webhook_secret_ciphertext = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                escalation = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_response_policies", x => x.id);
                table.CheckConstraint("ck_response_policies_window", "target_minutes > 0 AND deadline_minutes >= target_minutes");
                table.ForeignKey(
                    name: "fk_response_policies_asp_net_users_backup_user_id",
                    column: x => x.backup_user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_response_policies_asp_net_users_named_user_id",
                    column: x => x.named_user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_response_policies_contexts_task_context_id",
                    column: x => x.task_context_id,
                    principalTable: "contexts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_response_policies_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "user_context_settings",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                context_id = table.Column<Guid>(type: "uuid", nullable: false),
                switch_cost_minutes = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_context_settings", x => x.id);
                table.CheckConstraint("ck_user_context_settings_switch", "switch_cost_minutes BETWEEN 0 AND 120");
                table.ForeignKey(
                    name: "fk_user_context_settings_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_user_context_settings_contexts_context_id",
                    column: x => x.context_id,
                    principalTable: "contexts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_user_context_settings_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ai_usage",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                provider_id = table.Column<Guid>(type: "uuid", nullable: true),
                model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                feature = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                goal_id = table.Column<Guid>(type: "uuid", nullable: true),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                input_tokens = table.Column<int>(type: "integer", nullable: false),
                output_tokens = table.Column<int>(type: "integer", nullable: false),
                cached_tokens = table.Column<int>(type: "integer", nullable: false),
                speech_characters = table.Column<int>(type: "integer", nullable: false),
                cost = table.Column<decimal>(type: "numeric(14,6)", precision: 14, scale: 6, nullable: false),
                latency_ms = table.Column<int>(type: "integer", nullable: false),
                outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_ai_usage", x => x.id);
                table.ForeignKey(
                    name: "fk_ai_usage_ai_providers_provider_id",
                    column: x => x.provider_id,
                    principalTable: "ai_providers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_ai_usage_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_ai_usage_goals_goal_id",
                    column: x => x.goal_id,
                    principalTable: "goals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_ai_usage_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_ai_usage_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "constants",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: true),
                team_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                days = table.Column<int[]>(type: "integer[]", nullable: false),
                duration_minutes = table.Column<int>(type: "integer", nullable: false),
                window_start = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                window_end = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                manager_sees = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_constants", x => x.id);
                table.CheckConstraint("ck_constants_duration", "duration_minutes BETWEEN 1 AND 480");
                table.CheckConstraint("ck_constants_owner_or_team", "(owner_id IS NULL) <> (team_id IS NULL)");
                table.CheckConstraint("ck_constants_window", "(window_start IS NULL) = (window_end IS NULL) AND (window_start IS NULL OR window_end > window_start)");
                table.ForeignKey(
                    name: "fk_constants_asp_net_users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_constants_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_constants_teams_team_id",
                    column: x => x.team_id,
                    principalTable: "teams",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "load_targets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                team_id = table.Column<Guid>(type: "uuid", nullable: true),
                role = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                min_percent = table.Column<int>(type: "integer", nullable: false),
                max_percent = table.Column<int>(type: "integer", nullable: false),
                until = table.Column<DateOnly>(type: "date", nullable: true),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_load_targets", x => x.id);
                table.CheckConstraint("ck_load_targets_range", "min_percent >= 0 AND max_percent <= 150 AND min_percent <= max_percent");
                table.CheckConstraint("ck_load_targets_scope", "(scope = 'Organisation' AND team_id IS NULL AND role IS NULL AND user_id IS NULL) OR (scope = 'Team' AND team_id IS NOT NULL) OR (scope = 'Role' AND role IS NOT NULL) OR (scope = 'Person' AND user_id IS NOT NULL)");
                table.ForeignKey(
                    name: "fk_load_targets_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_load_targets_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_load_targets_teams_team_id",
                    column: x => x.team_id,
                    principalTable: "teams",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "team_members",
            columns: table => new
            {
                team_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_team_members", x => new { x.team_id, x.user_id });
                table.ForeignKey(
                    name: "fk_team_members_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_team_members_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_team_members_teams_team_id",
                    column: x => x.team_id,
                    principalTable: "teams",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "scheduled_blocks",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                recurring_work_id = table.Column<Guid>(type: "uuid", nullable: true),
                start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                pinned = table.Column<bool>(type: "boolean", nullable: false),
                part = table.Column<int>(type: "integer", nullable: false),
                part_count = table.Column<int>(type: "integer", nullable: false),
                planned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_scheduled_blocks", x => x.id);
                table.CheckConstraint("ck_scheduled_blocks_target", "(work_item_id IS NULL) <> (recurring_work_id IS NULL)");
                table.CheckConstraint("ck_scheduled_blocks_times", "\"end\" > start");
                table.ForeignKey(
                    name: "fk_scheduled_blocks_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_scheduled_blocks_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_scheduled_blocks_recurring_work_recurring_work_id",
                    column: x => x.recurring_work_id,
                    principalTable: "recurring_work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_scheduled_blocks_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "time_entries",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                recurring_work_id = table.Column<Guid>(type: "uuid", nullable: true),
                start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_time_entries", x => x.id);
                table.CheckConstraint("ck_time_entries_times", "\"end\" IS NULL OR \"end\" >= start");
                table.ForeignKey(
                    name: "fk_time_entries_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_time_entries_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_time_entries_recurring_work_recurring_work_id",
                    column: x => x.recurring_work_id,
                    principalTable: "recurring_work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_time_entries_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "trigger_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                external_id = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                detected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                client_tier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                response_seconds = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_trigger_events", x => x.id);
                table.ForeignKey(
                    name: "fk_trigger_events_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_trigger_events_response_policies_policy_id",
                    column: x => x.policy_id,
                    principalTable: "response_policies",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "ix_work_items_context_id",
            table: "work_items",
            column: "context_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_external_item_id",
            table: "work_items",
            column: "external_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_goal_id",
            table: "work_items",
            column: "goal_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_recurring_work_id",
            table: "work_items",
            column: "recurring_work_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_trigger_event_id",
            table: "work_items",
            column: "trigger_event_id");

        migrationBuilder.Sql("UPDATE work_items SET time_class = 'DeadlineBound' WHERE deadline_at IS NOT NULL;");

        migrationBuilder.AddCheckConstraint(
            name: "ck_work_items_min_block",
            table: "work_items",
            sql: "min_block_minutes BETWEEN 1 AND 1440");

        migrationBuilder.AddCheckConstraint(
            name: "ck_work_items_rank",
            table: "work_items",
            sql: "rank BETWEEN 0 AND 100");

        migrationBuilder.CreateIndex(
            name: "ix_plan_events_cause_work_item_id",
            table: "plan_events",
            column: "cause_work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_plan_events_org_id",
            table: "plan_events",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_plan_events_recurring_work_id",
            table: "plan_events",
            column: "recurring_work_id");

        migrationBuilder.CreateIndex(
            name: "ix_plan_events_user_id_at",
            table: "plan_events",
            columns: new[] { "user_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_asp_net_users_backup_user_id",
            table: "AspNetUsers",
            column: "backup_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_ai_providers_org_id",
            table: "ai_providers",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_ai_usage_goal_id",
            table: "ai_usage",
            column: "goal_id");

        migrationBuilder.CreateIndex(
            name: "ix_ai_usage_org_id_at",
            table: "ai_usage",
            columns: new[] { "org_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_ai_usage_provider_id",
            table: "ai_usage",
            column: "provider_id");

        migrationBuilder.CreateIndex(
            name: "ix_ai_usage_user_id_at",
            table: "ai_usage",
            columns: new[] { "user_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_ai_usage_work_item_id",
            table: "ai_usage",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_connection_id_external_id",
            table: "calendar_events",
            columns: new[] { "connection_id", "external_id" },
            unique: true,
            filter: "connection_id IS NOT NULL AND external_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_org_id",
            table: "calendar_events",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_calendar_events_user_id_start",
            table: "calendar_events",
            columns: new[] { "user_id", "start" });

        migrationBuilder.CreateIndex(
            name: "ix_client_tier_rules_org_id_pattern",
            table: "client_tier_rules",
            columns: new[] { "org_id", "pattern" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_commitments_committed_by_id_state",
            table: "commitments",
            columns: new[] { "committed_by_id", "state" });

        migrationBuilder.CreateIndex(
            name: "ix_commitments_org_id",
            table: "commitments",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_commitments_work_item_id",
            table: "commitments",
            column: "work_item_id",
            unique: true,
            filter: "state = 'Open'");

        migrationBuilder.CreateIndex(
            name: "ix_connections_connected_by_id",
            table: "connections",
            column: "connected_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_connections_org_id_provider_user_id",
            table: "connections",
            columns: new[] { "org_id", "provider", "user_id" });

        migrationBuilder.CreateIndex(
            name: "ix_connections_user_id",
            table: "connections",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_constants_org_id",
            table: "constants",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_constants_owner_id",
            table: "constants",
            column: "owner_id");

        migrationBuilder.CreateIndex(
            name: "ix_constants_team_id",
            table: "constants",
            column: "team_id");

        migrationBuilder.CreateIndex(
            name: "ix_contexts_org_id_name",
            table: "contexts",
            columns: new[] { "org_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_external_identities_org_id_provider_external_user_id",
            table: "external_identities",
            columns: new[] { "org_id", "provider", "external_user_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_external_identities_user_id",
            table: "external_identities",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_external_items_connection_id",
            table: "external_items",
            column: "connection_id");

        migrationBuilder.CreateIndex(
            name: "ix_external_items_org_id_provider_external_id",
            table: "external_items",
            columns: new[] { "org_id", "provider", "external_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_goals_assignee_id",
            table: "goals",
            column: "assignee_id");

        migrationBuilder.CreateIndex(
            name: "ix_goals_org_id_status",
            table: "goals",
            columns: new[] { "org_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_goals_owner_id",
            table: "goals",
            column: "owner_id");

        migrationBuilder.CreateIndex(
            name: "ix_goals_parent_goal_id",
            table: "goals",
            column: "parent_goal_id");

        migrationBuilder.CreateIndex(
            name: "ix_load_targets_org_id_scope",
            table: "load_targets",
            columns: new[] { "org_id", "scope" });

        migrationBuilder.CreateIndex(
            name: "ix_load_targets_team_id",
            table: "load_targets",
            column: "team_id");

        migrationBuilder.CreateIndex(
            name: "ix_load_targets_user_id",
            table: "load_targets",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_mcp_clients_client_id",
            table: "mcp_clients",
            column: "client_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_mcp_clients_org_id",
            table: "mcp_clients",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_mcp_clients_user_id",
            table: "mcp_clients",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_personal_access_tokens_org_id",
            table: "personal_access_tokens",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_personal_access_tokens_token_hash",
            table: "personal_access_tokens",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_personal_access_tokens_user_id",
            table: "personal_access_tokens",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_recurring_work_context_id",
            table: "recurring_work",
            column: "context_id");

        migrationBuilder.CreateIndex(
            name: "ix_recurring_work_org_id_owner_id",
            table: "recurring_work",
            columns: new[] { "org_id", "owner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_recurring_work_owner_id",
            table: "recurring_work",
            column: "owner_id");

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_backup_user_id",
            table: "response_policies",
            column: "backup_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_named_user_id",
            table: "response_policies",
            column: "named_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_org_id_name",
            table: "response_policies",
            columns: new[] { "org_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_task_context_id",
            table: "response_policies",
            column: "task_context_id");

        migrationBuilder.CreateIndex(
            name: "ix_scheduled_blocks_org_id",
            table: "scheduled_blocks",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_scheduled_blocks_recurring_work_id",
            table: "scheduled_blocks",
            column: "recurring_work_id");

        migrationBuilder.CreateIndex(
            name: "ix_scheduled_blocks_user_id_start",
            table: "scheduled_blocks",
            columns: new[] { "user_id", "start" });

        migrationBuilder.CreateIndex(
            name: "ix_scheduled_blocks_work_item_id",
            table: "scheduled_blocks",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_team_members_org_id",
            table: "team_members",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_team_members_user_id",
            table: "team_members",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_teams_manager_id",
            table: "teams",
            column: "manager_id");

        migrationBuilder.CreateIndex(
            name: "ix_teams_org_id_name",
            table: "teams",
            columns: new[] { "org_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_time_entries_org_id",
            table: "time_entries",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_time_entries_recurring_work_id",
            table: "time_entries",
            column: "recurring_work_id");

        migrationBuilder.CreateIndex(
            name: "ix_time_entries_user_id_start",
            table: "time_entries",
            columns: new[] { "user_id", "start" });

        migrationBuilder.CreateIndex(
            name: "ix_time_entries_work_item_id",
            table: "time_entries",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_trigger_events_org_id_source_external_id",
            table: "trigger_events",
            columns: new[] { "org_id", "source", "external_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_trigger_events_policy_id",
            table: "trigger_events",
            column: "policy_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_context_settings_context_id",
            table: "user_context_settings",
            column: "context_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_context_settings_org_id",
            table: "user_context_settings",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_context_settings_user_id_context_id",
            table: "user_context_settings",
            columns: new[] { "user_id", "context_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_working_hours_org_id",
            table: "working_hours",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_working_hours_user_id",
            table: "working_hours",
            column: "user_id",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "fk_asp_net_users_asp_net_users_backup_user_id",
            table: "AspNetUsers",
            column: "backup_user_id",
            principalTable: "AspNetUsers",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_plan_events_asp_net_users_user_id",
            table: "plan_events",
            column: "user_id",
            principalTable: "AspNetUsers",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "fk_plan_events_organisations_org_id",
            table: "plan_events",
            column: "org_id",
            principalTable: "organisations",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "fk_plan_events_recurring_work_recurring_work_id",
            table: "plan_events",
            column: "recurring_work_id",
            principalTable: "recurring_work",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "fk_plan_events_work_items_cause_work_item_id",
            table: "plan_events",
            column: "cause_work_item_id",
            principalTable: "work_items",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_work_items_contexts_context_id",
            table: "work_items",
            column: "context_id",
            principalTable: "contexts",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_work_items_external_items_external_item_id",
            table: "work_items",
            column: "external_item_id",
            principalTable: "external_items",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_work_items_goals_goal_id",
            table: "work_items",
            column: "goal_id",
            principalTable: "goals",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_work_items_recurring_work_recurring_work_id",
            table: "work_items",
            column: "recurring_work_id",
            principalTable: "recurring_work",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_work_items_trigger_events_trigger_event_id",
            table: "work_items",
            column: "trigger_event_id",
            principalTable: "trigger_events",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_asp_net_users_asp_net_users_backup_user_id",
            table: "AspNetUsers");

        migrationBuilder.DropForeignKey(
            name: "fk_plan_events_asp_net_users_user_id",
            table: "plan_events");

        migrationBuilder.DropForeignKey(
            name: "fk_plan_events_organisations_org_id",
            table: "plan_events");

        migrationBuilder.DropForeignKey(
            name: "fk_plan_events_recurring_work_recurring_work_id",
            table: "plan_events");

        migrationBuilder.DropForeignKey(
            name: "fk_plan_events_work_items_cause_work_item_id",
            table: "plan_events");

        migrationBuilder.DropForeignKey(
            name: "fk_work_items_contexts_context_id",
            table: "work_items");

        migrationBuilder.DropForeignKey(
            name: "fk_work_items_external_items_external_item_id",
            table: "work_items");

        migrationBuilder.DropForeignKey(
            name: "fk_work_items_goals_goal_id",
            table: "work_items");

        migrationBuilder.DropForeignKey(
            name: "fk_work_items_recurring_work_recurring_work_id",
            table: "work_items");

        migrationBuilder.DropForeignKey(
            name: "fk_work_items_trigger_events_trigger_event_id",
            table: "work_items");

        migrationBuilder.DropTable(
            name: "ai_usage");

        migrationBuilder.DropTable(
            name: "calendar_events");

        migrationBuilder.DropTable(
            name: "client_tier_rules");

        migrationBuilder.DropTable(
            name: "commitments");

        migrationBuilder.DropTable(
            name: "constants");

        migrationBuilder.DropTable(
            name: "external_identities");

        migrationBuilder.DropTable(
            name: "external_items");

        migrationBuilder.DropTable(
            name: "load_targets");

        migrationBuilder.DropTable(
            name: "mcp_clients");

        migrationBuilder.DropTable(
            name: "personal_access_tokens");

        migrationBuilder.DropTable(
            name: "scheduled_blocks");

        migrationBuilder.DropTable(
            name: "team_members");

        migrationBuilder.DropTable(
            name: "time_entries");

        migrationBuilder.DropTable(
            name: "trigger_events");

        migrationBuilder.DropTable(
            name: "user_context_settings");

        migrationBuilder.DropTable(
            name: "working_hours");

        migrationBuilder.DropTable(
            name: "ai_providers");

        migrationBuilder.DropTable(
            name: "goals");

        migrationBuilder.DropTable(
            name: "connections");

        migrationBuilder.DropTable(
            name: "teams");

        migrationBuilder.DropTable(
            name: "recurring_work");

        migrationBuilder.DropTable(
            name: "response_policies");

        migrationBuilder.DropTable(
            name: "contexts");

        migrationBuilder.DropIndex(
            name: "ix_work_items_context_id",
            table: "work_items");

        migrationBuilder.DropIndex(
            name: "ix_work_items_external_item_id",
            table: "work_items");

        migrationBuilder.DropIndex(
            name: "ix_work_items_goal_id",
            table: "work_items");

        migrationBuilder.DropIndex(
            name: "ix_work_items_recurring_work_id",
            table: "work_items");

        migrationBuilder.DropIndex(
            name: "ix_work_items_trigger_event_id",
            table: "work_items");

        migrationBuilder.DropCheckConstraint(
            name: "ck_work_items_min_block",
            table: "work_items");

        migrationBuilder.DropCheckConstraint(
            name: "ck_work_items_rank",
            table: "work_items");

        migrationBuilder.DropIndex(
            name: "ix_plan_events_cause_work_item_id",
            table: "plan_events");

        migrationBuilder.DropIndex(
            name: "ix_plan_events_org_id",
            table: "plan_events");

        migrationBuilder.DropIndex(
            name: "ix_plan_events_recurring_work_id",
            table: "plan_events");

        migrationBuilder.DropIndex(
            name: "ix_plan_events_user_id_at",
            table: "plan_events");

        migrationBuilder.DropIndex(
            name: "ix_asp_net_users_backup_user_id",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "context_id",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "target_at",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "depends_on",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "external_item_id",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "goal_id",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "hint_effort_seconds",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "horizon",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "manager_effort_seconds",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "min_block_minutes",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "not_before",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "rank_pinned",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "recurring_work_id",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "splittable",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "time_class",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "trigger_event_id",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "after",
            table: "plan_events");

        migrationBuilder.DropColumn(
            name: "before",
            table: "plan_events");

        migrationBuilder.DropColumn(
            name: "cause_work_item_id",
            table: "plan_events");

        migrationBuilder.DropColumn(
            name: "recurring_work_id",
            table: "plan_events");

        migrationBuilder.DropColumn(
            name: "user_id",
            table: "plan_events");

        migrationBuilder.DropColumn(
            name: "business_hours",
            table: "organisations");

        migrationBuilder.DropColumn(
            name: "default_switch_cost_minutes",
            table: "organisations");

        migrationBuilder.DropColumn(
            name: "monthly_ai_budget",
            table: "organisations");

        migrationBuilder.DropColumn(
            name: "backup_user_id",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "job_role",
            table: "AspNetUsers");

        migrationBuilder.RenameColumn(
            name: "deadline_at",
            table: "work_items",
            newName: "due_at");

        migrationBuilder.RenameColumn(
            name: "rank",
            table: "work_items",
            newName: "priority");

        migrationBuilder.AlterColumn<string>(
            name: "status",
            table: "work_items",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(32)",
            oldMaxLength: 32);

        migrationBuilder.AlterColumn<int>(
            name: "effort_seconds",
            table: "work_items",
            type: "integer",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "integer",
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "work_item_id",
            table: "plan_events",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "kind",
            table: "plan_events",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(32)",
            oldMaxLength: 32);

        migrationBuilder.AlterColumn<string>(
            name: "mode",
            table: "organisations",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(32)",
            oldMaxLength: 32);

        migrationBuilder.AddCheckConstraint(
            name: "ck_work_items_priority",
            table: "work_items",
            sql: "priority BETWEEN 1 AND 10");
    }
}
