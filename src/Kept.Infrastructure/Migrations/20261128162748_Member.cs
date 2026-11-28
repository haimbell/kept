using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128162748_Member : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "reason_code",
            table: "plan_events",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "attention_dismissals",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                plan_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attention_dismissals", x => x.id);
                table.CheckConstraint("ck_attention_dismissals_target", "(work_item_id IS NULL) <> (plan_event_id IS NULL)");
                table.ForeignKey(
                    name: "fk_attention_dismissals_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_attention_dismissals_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_attention_dismissals_plan_events_plan_event_id",
                    column: x => x.plan_event_id,
                    principalTable: "plan_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_attention_dismissals_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_attention_dismissals_org_id",
            table: "attention_dismissals",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_attention_dismissals_plan_event_id",
            table: "attention_dismissals",
            column: "plan_event_id");

        migrationBuilder.CreateIndex(
            name: "ix_attention_dismissals_user_id_plan_event_id",
            table: "attention_dismissals",
            columns: new[] { "user_id", "plan_event_id" },
            unique: true,
            filter: "plan_event_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_attention_dismissals_user_id_work_item_id",
            table: "attention_dismissals",
            columns: new[] { "user_id", "work_item_id" },
            unique: true,
            filter: "work_item_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_attention_dismissals_work_item_id",
            table: "attention_dismissals",
            column: "work_item_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "attention_dismissals");

        migrationBuilder.DropColumn(
            name: "reason_code",
            table: "plan_events");
    }
}
