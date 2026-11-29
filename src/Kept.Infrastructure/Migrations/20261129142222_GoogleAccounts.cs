using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129142222_GoogleAccounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "private",
            table: "work_items",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "label",
            table: "connections",
            type: "character varying(60)",
            maxLength: 60,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "private",
            table: "connections",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Existing personal Google connections get the label Kept would guess, and gmail.com accounts start private.
        migrationBuilder.Sql("""
            UPDATE connections SET
              label = CASE WHEN lower(display_name) LIKE '%@gmail.com' OR lower(display_name) LIKE '%@googlemail.com' THEN 'Personal' ELSE 'Work' END,
              private = (lower(display_name) LIKE '%@gmail.com' OR lower(display_name) LIKE '%@googlemail.com')
            WHERE scope = 'User' AND provider IN ('gmail', 'google-calendar');
            UPDATE work_items w SET private = true
            WHERE EXISTS (SELECT 1 FROM incoming_signals s JOIN connections c ON c.id = s.connection_id
                          WHERE s.work_item_id = w.id AND s.outcome = 'Created' AND c.private);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "private",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "label",
            table: "connections");

        migrationBuilder.DropColumn(
            name: "private",
            table: "connections");
    }
}
