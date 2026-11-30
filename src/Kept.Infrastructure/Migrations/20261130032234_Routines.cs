using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130032234_Routines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "routine_due",
            table: "work_items",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "routine_id",
            table: "work_items",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "routines",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                cadence = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                day_of_month = table.Column<int>(type: "integer", nullable: true),
                weekday = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                lead_days = table.Column<int>(type: "integer", nullable: false),
                effort_minutes = table.Column<int>(type: "integer", nullable: false),
                owner_effort_minutes = table.Column<int>(type: "integer", nullable: true),
                state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_routines", x => x.id);
                table.CheckConstraint("ck_routines_due", "(cadence = 'Monthly' AND day_of_month BETWEEN 1 AND 31) OR (cadence = 'Weekly' AND weekday IS NOT NULL)");
                table.CheckConstraint("ck_routines_effort", "effort_minutes BETWEEN 1 AND 10080");
                table.CheckConstraint("ck_routines_lead", "lead_days BETWEEN 0 AND 27");
                table.ForeignKey(
                    name: "fk_routines_asp_net_users_created_by_id",
                    column: x => x.created_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_routines_asp_net_users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_routines_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_work_items_routine_id_routine_due",
            table: "work_items",
            columns: new[] { "routine_id", "routine_due" },
            unique: true,
            filter: "routine_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_routines_created_by_id",
            table: "routines",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_routines_org_id_owner_id",
            table: "routines",
            columns: new[] { "org_id", "owner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_routines_org_id_state",
            table: "routines",
            columns: new[] { "org_id", "state" });

        migrationBuilder.CreateIndex(
            name: "ix_routines_owner_id",
            table: "routines",
            column: "owner_id");

        migrationBuilder.AddForeignKey(
            name: "fk_work_items_routines_routine_id",
            table: "work_items",
            column: "routine_id",
            principalTable: "routines",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_work_items_routines_routine_id",
            table: "work_items");

        migrationBuilder.DropTable(
            name: "routines");

        migrationBuilder.DropIndex(
            name: "ix_work_items_routine_id_routine_due",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "routine_due",
            table: "work_items");

        migrationBuilder.DropColumn(
            name: "routine_id",
            table: "work_items");
    }
}
