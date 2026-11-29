using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128221558_Intake : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "incoming_signals",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                external_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                thread_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                action_title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                snippet = table.Column<string>(type: "character varying(280)", maxLength: 280, nullable: true),
                actor_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                actor_key = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                actor_bot = table.Column<bool>(type: "boolean", nullable: false),
                channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                urgency = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                related_urls = table.Column<List<string>>(type: "text[]", nullable: false),
                hints_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                resolved_in_source = table.Column<bool>(type: "boolean", nullable: false),
                resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                decided_by = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                rule = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                trigger_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                effort_minutes = table.Column<int>(type: "integer", nullable: true),
                min_block_minutes = table.Column<int>(type: "integer", nullable: true),
                context = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                model = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                suggest_done = table.Column<bool>(type: "boolean", nullable: false),
                feedback = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                feedback_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                feedback_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_incoming_signals", x => x.id);
                table.ForeignKey(
                    name: "fk_incoming_signals_asp_net_users_resolved_by_user_id",
                    column: x => x.resolved_by_user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_incoming_signals_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_incoming_signals_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_incoming_signals_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_incoming_signals_trigger_events_trigger_event_id",
                    column: x => x.trigger_event_id,
                    principalTable: "trigger_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_incoming_signals_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "intake_rules",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                channel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                actor_key = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                from_signal_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_intake_rules", x => x.id);
                table.ForeignKey(
                    name: "fk_intake_rules_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_intake_rules_incoming_signals_from_signal_id",
                    column: x => x.from_signal_id,
                    principalTable: "incoming_signals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_intake_rules_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "work_item_sources",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                signal_id = table.Column<Guid>(type: "uuid", nullable: true),
                provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                external_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                thread_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_item_sources", x => x.id);
                table.ForeignKey(
                    name: "fk_work_item_sources_incoming_signals_signal_id",
                    column: x => x.signal_id,
                    principalTable: "incoming_signals",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_work_item_sources_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_item_sources_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_connection_id",
            table: "incoming_signals",
            column: "connection_id");

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_org_id_provider_external_id_user_id",
            table: "incoming_signals",
            columns: new[] { "org_id", "provider", "external_id", "user_id" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_org_id_received_at",
            table: "incoming_signals",
            columns: new[] { "org_id", "received_at" });

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_resolved_by_user_id",
            table: "incoming_signals",
            column: "resolved_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_trigger_event_id",
            table: "incoming_signals",
            column: "trigger_event_id");

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_user_id_received_at",
            table: "incoming_signals",
            columns: new[] { "user_id", "received_at" });

        migrationBuilder.CreateIndex(
            name: "ix_incoming_signals_work_item_id",
            table: "incoming_signals",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_intake_rules_from_signal_id",
            table: "intake_rules",
            column: "from_signal_id");

        migrationBuilder.CreateIndex(
            name: "ix_intake_rules_org_id",
            table: "intake_rules",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_intake_rules_user_id_provider",
            table: "intake_rules",
            columns: new[] { "user_id", "provider" });

        migrationBuilder.CreateIndex(
            name: "ix_work_item_sources_org_id_provider_thread_id",
            table: "work_item_sources",
            columns: new[] { "org_id", "provider", "thread_id" });

        migrationBuilder.CreateIndex(
            name: "ix_work_item_sources_signal_id",
            table: "work_item_sources",
            column: "signal_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_item_sources_work_item_id_provider_external_id",
            table: "work_item_sources",
            columns: new[] { "work_item_id", "provider", "external_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "intake_rules");

        migrationBuilder.DropTable(
            name: "work_item_sources");

        migrationBuilder.DropTable(
            name: "incoming_signals");
    }
}
