using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128224054_Slack : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "slack_settings",
            columns: table => new
            {
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                ignored_channels = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                count_bots = table.Column<bool>(type: "boolean", nullable: false),
                reminders = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_slack_settings", x => x.org_id);
                table.ForeignKey(
                    name: "fk_slack_settings_asp_net_users_updated_by_id",
                    column: x => x.updated_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_slack_settings_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_slack_settings_updated_by_id",
            table: "slack_settings",
            column: "updated_by_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "slack_settings");
    }
}
