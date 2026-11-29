using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129093906_AiKeyStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "key_checked_at",
            table: "ai_providers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "key_status",
            table: "ai_providers",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Untested");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "key_checked_at",
            table: "ai_providers");

        migrationBuilder.DropColumn(
            name: "key_status",
            table: "ai_providers");
    }
}
