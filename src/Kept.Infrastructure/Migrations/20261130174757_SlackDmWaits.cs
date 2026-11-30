using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130174757_SlackDmWaits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "read_wait_minutes",
            table: "slack_settings",
            type: "integer",
            nullable: false,
            // Existing orgs get the same defaults as new ones (SlackSettings).
            defaultValue: 15);

        migrationBuilder.AddColumn<int>(
            name: "unread_wait_minutes",
            table: "slack_settings",
            type: "integer",
            nullable: false,
            defaultValue: 120);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "read_wait_minutes",
            table: "slack_settings");

        migrationBuilder.DropColumn(
            name: "unread_wait_minutes",
            table: "slack_settings");
    }
}
