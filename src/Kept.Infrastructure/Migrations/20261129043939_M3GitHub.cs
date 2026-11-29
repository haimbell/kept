using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129043939_M3GitHub : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "app_id",
            table: "connector_apps",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "private_key_ciphertext",
            table: "connector_apps",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "slug",
            table: "connector_apps",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "github_installations",
            columns: table => new
            {
                installation_id = table.Column<long>(type: "bigint", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                account_login = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                account_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                repository_selection = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                repositories = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                suspended = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_github_installations", x => x.installation_id);
                table.ForeignKey(
                    name: "fk_github_installations_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_github_installations_org_id",
            table: "github_installations",
            column: "org_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "github_installations");

        migrationBuilder.DropColumn(
            name: "app_id",
            table: "connector_apps");

        migrationBuilder.DropColumn(
            name: "private_key_ciphertext",
            table: "connector_apps");

        migrationBuilder.DropColumn(
            name: "slug",
            table: "connector_apps");
    }
}
