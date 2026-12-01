using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261201042024_LastActive : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "last_active_at",
            table: "AspNetUsers",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "last_active_at",
            table: "AspNetUsers");
    }
}
