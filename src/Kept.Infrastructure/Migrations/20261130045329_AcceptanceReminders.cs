using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130045329_AcceptanceReminders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "reminder_levels",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                interval_minutes = table.Column<int>(type: "integer", nullable: false),
                at_block_end = table.Column<bool>(type: "boolean", nullable: false),
                by_slack = table.Column<bool>(type: "boolean", nullable: false),
                is_default = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_reminder_levels", x => x.id);
                table.CheckConstraint("ck_reminder_levels_interval", "interval_minutes BETWEEN 15 AND 10080");
                table.ForeignKey(
                    name: "fk_reminder_levels_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "task_acceptances",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                waiting_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                seen_via = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                reminders = table.Column<int>(type: "integer", nullable: false),
                last_reminded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                reply = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                replied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                token_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_acceptances", x => x.id);
                table.ForeignKey(
                    name: "fk_task_acceptances_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_acceptances_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_task_acceptances_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "reminder_assignments",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                level_id = table.Column<Guid>(type: "uuid", nullable: false),
                set_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_reminder_assignments", x => x.user_id);
                table.ForeignKey(
                    name: "fk_reminder_assignments_asp_net_users_set_by_id",
                    column: x => x.set_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_reminder_assignments_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_reminder_assignments_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_reminder_assignments_reminder_levels_level_id",
                    column: x => x.level_id,
                    principalTable: "reminder_levels",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_reminder_assignments_level_id",
            table: "reminder_assignments",
            column: "level_id");

        migrationBuilder.CreateIndex(
            name: "ix_reminder_assignments_org_id",
            table: "reminder_assignments",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_reminder_assignments_set_by_id",
            table: "reminder_assignments",
            column: "set_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_reminder_levels_org_id",
            table: "reminder_levels",
            column: "org_id",
            unique: true,
            filter: "is_default");

        migrationBuilder.CreateIndex(
            name: "ix_reminder_levels_org_id_key",
            table: "reminder_levels",
            columns: new[] { "org_id", "key" },
            unique: true,
            filter: "key IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_task_acceptances_org_id",
            table: "task_acceptances",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_acceptances_token_hash",
            table: "task_acceptances",
            column: "token_hash",
            unique: true,
            filter: "token_hash IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_task_acceptances_user_id",
            table: "task_acceptances",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_acceptances_work_item_id_user_id",
            table: "task_acceptances",
            columns: new[] { "work_item_id", "user_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "reminder_assignments");

        migrationBuilder.DropTable(
            name: "task_acceptances");

        migrationBuilder.DropTable(
            name: "reminder_levels");
    }
}
