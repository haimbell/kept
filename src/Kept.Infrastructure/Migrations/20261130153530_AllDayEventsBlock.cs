using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130153530_AllDayEventsBlock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "blocks",
            table: "calendar_events",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "out_of_office",
            table: "calendar_events",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Timed leave only ever came from out of office. All-day leave may be a birthday or a reminder: Kept can't tell
        // from what is stored, so calendars read in full on their next sync and every event is classified again.
        migrationBuilder.Sql("UPDATE calendar_events SET out_of_office = true WHERE kind = 'Leave' AND NOT all_day;");
        migrationBuilder.Sql("UPDATE connections SET sync_cursor = NULL WHERE provider = 'google-calendar';");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "blocks",
            table: "calendar_events");

        migrationBuilder.DropColumn(
            name: "out_of_office",
            table: "calendar_events");
    }
}
