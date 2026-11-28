using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128163755_Sources : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "key",
            table: "response_policies",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "last_assigned_user_id",
            table: "response_policies",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<List<string>>(
            name: "sender_filters",
            table: "response_policies",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'");

        migrationBuilder.AddColumn<Guid>(
            name: "shared_inbox_connection_id",
            table: "response_policies",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "alerts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                level = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                trigger_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                step = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                slot_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                slot_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_alerts", x => x.id);
                table.ForeignKey(
                    name: "fk_alerts_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_alerts_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_alerts_trigger_events_trigger_event_id",
                    column: x => x.trigger_event_id,
                    principalTable: "trigger_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_alerts_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "crm_records",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                domain = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                emails = table.Column<List<string>>(type: "text[]", nullable: false),
                company_external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                tier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_crm_records", x => x.id);
                table.ForeignKey(
                    name: "fk_crm_records_asp_net_users_owner_user_id",
                    column: x => x.owner_user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_crm_records_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_crm_records_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "job_leases",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                next_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                lease_owner = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                failures = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_leases", x => x.key);
                table.ForeignKey(
                    name: "fk_job_leases_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_job_leases_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "trigger_threads",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                trigger_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                thread_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                sender_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                sender_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                last_inbound_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                replied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                replied_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                suggestion_dismissed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_trigger_threads", x => x.id);
                table.ForeignKey(
                    name: "fk_trigger_threads_asp_net_users_replied_by_user_id",
                    column: x => x.replied_by_user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_trigger_threads_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_trigger_threads_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_trigger_threads_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_trigger_threads_trigger_events_trigger_event_id",
                    column: x => x.trigger_event_id,
                    principalTable: "trigger_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_key",
            table: "response_policies",
            column: "key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_last_assigned_user_id",
            table: "response_policies",
            column: "last_assigned_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_response_policies_shared_inbox_connection_id",
            table: "response_policies",
            column: "shared_inbox_connection_id");

        migrationBuilder.CreateIndex(
            name: "ix_alerts_org_id",
            table: "alerts",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_alerts_trigger_event_id",
            table: "alerts",
            column: "trigger_event_id");

        migrationBuilder.CreateIndex(
            name: "ix_alerts_user_id_created_at",
            table: "alerts",
            columns: new[] { "user_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_alerts_user_id_work_item_id_kind_step",
            table: "alerts",
            columns: new[] { "user_id", "work_item_id", "kind", "step" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_alerts_work_item_id",
            table: "alerts",
            column: "work_item_id");

        migrationBuilder.CreateIndex(
            name: "ix_crm_records_connection_id_kind_external_id",
            table: "crm_records",
            columns: new[] { "connection_id", "kind", "external_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_crm_records_emails",
            table: "crm_records",
            column: "emails")
            .Annotation("Npgsql:IndexMethod", "gin");

        migrationBuilder.CreateIndex(
            name: "ix_crm_records_org_id_domain",
            table: "crm_records",
            columns: new[] { "org_id", "domain" });

        migrationBuilder.CreateIndex(
            name: "ix_crm_records_owner_user_id",
            table: "crm_records",
            column: "owner_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_job_leases_connection_id",
            table: "job_leases",
            column: "connection_id");

        migrationBuilder.CreateIndex(
            name: "ix_job_leases_next_run_at",
            table: "job_leases",
            column: "next_run_at");

        migrationBuilder.CreateIndex(
            name: "ix_job_leases_org_id",
            table: "job_leases",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_trigger_threads_connection_id_thread_id_trigger_event_id",
            table: "trigger_threads",
            columns: new[] { "connection_id", "thread_id", "trigger_event_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_trigger_threads_org_id",
            table: "trigger_threads",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_trigger_threads_replied_by_user_id",
            table: "trigger_threads",
            column: "replied_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_trigger_threads_trigger_event_id",
            table: "trigger_threads",
            column: "trigger_event_id");

        migrationBuilder.CreateIndex(
            name: "ix_trigger_threads_user_id",
            table: "trigger_threads",
            column: "user_id");

        migrationBuilder.AddForeignKey(
            name: "fk_response_policies_asp_net_users_last_assigned_user_id",
            table: "response_policies",
            column: "last_assigned_user_id",
            principalTable: "AspNetUsers",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_response_policies_connections_shared_inbox_connection_id",
            table: "response_policies",
            column: "shared_inbox_connection_id",
            principalTable: "connections",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_response_policies_asp_net_users_last_assigned_user_id",
            table: "response_policies");

        migrationBuilder.DropForeignKey(
            name: "fk_response_policies_connections_shared_inbox_connection_id",
            table: "response_policies");

        migrationBuilder.DropTable(
            name: "alerts");

        migrationBuilder.DropTable(
            name: "crm_records");

        migrationBuilder.DropTable(
            name: "job_leases");

        migrationBuilder.DropTable(
            name: "trigger_threads");

        migrationBuilder.DropIndex(
            name: "ix_response_policies_key",
            table: "response_policies");

        migrationBuilder.DropIndex(
            name: "ix_response_policies_last_assigned_user_id",
            table: "response_policies");

        migrationBuilder.DropIndex(
            name: "ix_response_policies_shared_inbox_connection_id",
            table: "response_policies");

        migrationBuilder.DropColumn(
            name: "key",
            table: "response_policies");

        migrationBuilder.DropColumn(
            name: "last_assigned_user_id",
            table: "response_policies");

        migrationBuilder.DropColumn(
            name: "sender_filters",
            table: "response_policies");

        migrationBuilder.DropColumn(
            name: "shared_inbox_connection_id",
            table: "response_policies");
    }
}
