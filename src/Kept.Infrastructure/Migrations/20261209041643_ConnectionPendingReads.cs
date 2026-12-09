using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261209041643_ConnectionPendingReads : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "pending_reads",
            table: "connections",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "pending_reads",
            table: "connections");
    }
}
