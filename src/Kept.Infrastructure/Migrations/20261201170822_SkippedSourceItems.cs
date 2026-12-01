using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261201170822_SkippedSourceItems : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "skipped_source_items",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                channel = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                group_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                @for = table.Column<string>(name: "for", type: "character varying(200)", maxLength: 200, nullable: true),
                reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_skipped_source_items", x => x.id);
                table.ForeignKey(
                    name: "fk_skipped_source_items_connections_connection_id",
                    column: x => x.connection_id,
                    principalTable: "connections",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_skipped_source_items_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_skipped_source_items_connection_id_occurred_at",
            table: "skipped_source_items",
            columns: new[] { "connection_id", "occurred_at" });

        migrationBuilder.CreateIndex(
            name: "ix_skipped_source_items_org_id",
            table: "skipped_source_items",
            column: "org_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "skipped_source_items");
    }
}
