using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129043804_M3SetupProgress : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "setup_completed_at",
            table: "AspNetUsers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "setup_step",
            table: "AspNetUsers",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "setup_template",
            table: "AspNetUsers",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        // People who were here before the wizard existed have set up already: don't send them into it.
        migrationBuilder.Sql("""UPDATE "AspNetUsers" SET setup_completed_at = now() WHERE setup_completed_at IS NULL;""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "setup_completed_at",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "setup_step",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "setup_template",
            table: "AspNetUsers");
    }
}
