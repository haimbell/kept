using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261230173227_FrameMisses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "frame_misses",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                frame_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                basis = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                away_until = table.Column<DateOnly>(type: "date", nullable: true),
                suggested_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                suggested_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                cleared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                answer = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_frame_misses", x => x.id);
                table.ForeignKey(
                    name: "fk_frame_misses_asp_net_users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_frame_misses_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_frame_misses_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_frame_misses_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_frame_misses_org_id",
            table: "frame_misses",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_frame_misses_owner_id",
            table: "frame_misses",
            column: "owner_id");

        migrationBuilder.CreateIndex(
            name: "ix_frame_misses_user_id_answered_at",
            table: "frame_misses",
            columns: new[] { "user_id", "answered_at" });

        migrationBuilder.CreateIndex(
            name: "ix_frame_misses_work_item_id",
            table: "frame_misses",
            column: "work_item_id",
            unique: true,
            filter: "answered_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "frame_misses");
    }
}
