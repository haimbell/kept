using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129143440_CheckIns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "channel",
            table: "notification_settings",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            // Existing people keep getting pushes.
            defaultValue: "Push");

        migrationBuilder.AddColumn<bool>(
            name: "check_ins",
            table: "notification_settings",
            type: "boolean",
            nullable: false,
            // Check-ins are on by default, as every other kind.
            defaultValue: true);

        migrationBuilder.AddColumn<string>(
            name: "bot_token_ciphertext",
            table: "connector_apps",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "public_url",
            table: "connector_apps",
            type: "character varying(300)",
            maxLength: 300,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "check_ins",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                block_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                block_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                next_work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                next_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                next_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                answer = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                answered_via = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                slack_channel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                slack_ts = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_check_ins", x => x.id);
                table.ForeignKey(
                    name: "fk_check_ins_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_check_ins_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_check_ins_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_check_ins_org_id",
            table: "check_ins",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_check_ins_token_hash",
            table: "check_ins",
            column: "token_hash",
            unique: true,
            filter: "token_hash IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_check_ins_user_id_key",
            table: "check_ins",
            columns: new[] { "user_id", "key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_check_ins_user_id_state",
            table: "check_ins",
            columns: new[] { "user_id", "state" });

        migrationBuilder.CreateIndex(
            name: "ix_check_ins_work_item_id",
            table: "check_ins",
            column: "work_item_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "check_ins");

        migrationBuilder.DropColumn(
            name: "channel",
            table: "notification_settings");

        migrationBuilder.DropColumn(
            name: "check_ins",
            table: "notification_settings");

        migrationBuilder.DropColumn(
            name: "bot_token_ciphertext",
            table: "connector_apps");

        migrationBuilder.DropColumn(
            name: "public_url",
            table: "connector_apps");
    }
}
