using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261230063418_TimeOffTitles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // All-day events marked free were skipped, and Google sends only what changed since the cursor: calendars read in
        // full on their next sync, so time off that is already in them is found. The person's own choices stay.
        migrationBuilder.Sql("UPDATE connections SET sync_cursor = NULL WHERE provider = 'google-calendar';");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Nothing to undo: the next sync stores a new cursor.
    }
}
