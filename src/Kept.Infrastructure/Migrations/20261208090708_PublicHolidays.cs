using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261208090708_PublicHolidays : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "country",
            table: "AspNetUsers",
            type: "character varying(2)",
            maxLength: 2,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "public_holidays",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                local_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                off = table.Column<bool>(type: "boolean", nullable: false),
                manual = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_public_holidays", x => x.id);
                table.ForeignKey(
                    name: "fk_public_holidays_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_public_holidays_org_id_country_date",
            table: "public_holidays",
            columns: new[] { "org_id", "country", "date" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "public_holidays");

        migrationBuilder.DropColumn(
            name: "country",
            table: "AspNetUsers");
    }
}
