using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261230072038_PlanChanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "plan_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                recurring_work_id = table.Column<Guid>(type: "uuid", nullable: true),
                added = table.Column<bool>(type: "boolean", nullable: false),
                moved = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "jsonb", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                undone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_plan_changes", x => x.id);
                table.ForeignKey(
                    name: "fk_plan_changes_asp_net_users_actor_id",
                    column: x => x.actor_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_plan_changes_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_plan_changes_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_plan_changes_recurring_work_recurring_work_id",
                    column: x => x.recurring_work_id,
                    principalTable: "recurring_work",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_plan_changes_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_plan_changes_actor_id_at",
            table: "plan_changes",
            columns: new[] { "actor_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_plan_changes_org_id",
            table: "plan_changes",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_plan_changes_recurring_work_id",
            table: "plan_changes",
            column: "recurring_work_id");

        migrationBuilder.CreateIndex(
            name: "ix_plan_changes_user_id_at",
            table: "plan_changes",
            columns: new[] { "user_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_plan_changes_work_item_id",
            table: "plan_changes",
            column: "work_item_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "plan_changes");
    }
}
