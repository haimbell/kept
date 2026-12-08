using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261208100013_ConnectionLastEventAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "last_event_at",
            table: "connections",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "last_event_at",
            table: "connections");
    }
}
