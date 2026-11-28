using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128150806_WorkItems : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "work_items",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                notes = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                priority = table.Column<int>(type: "integer", nullable: false),
                effort_seconds = table.Column<int>(type: "integer", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                tags = table.Column<List<string>>(type: "text[]", nullable: false),
                source_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_items", x => x.id);
                table.CheckConstraint("ck_work_items_priority", "priority BETWEEN 1 AND 10");
                table.ForeignKey(
                    name: "fk_work_items_asp_net_users_created_by_id",
                    column: x => x.created_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_items_asp_net_users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_work_items_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "plan_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                changed = table.Column<List<string>>(type: "text[]", nullable: false),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_plan_events", x => x.id);
                table.ForeignKey(
                    name: "fk_plan_events_asp_net_users_actor_id",
                    column: x => x.actor_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_plan_events_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_plan_events_actor_id",
            table: "plan_events",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_plan_events_work_item_id_at",
            table: "plan_events",
            columns: new[] { "work_item_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_work_items_created_by_id",
            table: "work_items",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_work_items_org_id_owner_id_status",
            table: "work_items",
            columns: new[] { "org_id", "owner_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_work_items_owner_id",
            table: "work_items",
            column: "owner_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "plan_events");

        migrationBuilder.DropTable(
            name: "work_items");
    }
}
