using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129035831_ConnectorApps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "connector_apps",
            columns: table => new
            {
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                client_id = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                client_secret_ciphertext = table.Column<string>(type: "text", nullable: true),
                signing_secret_ciphertext = table.Column<string>(type: "text", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_connector_apps", x => new { x.org_id, x.key });
                table.ForeignKey(
                    name: "fk_connector_apps_asp_net_users_updated_by_id",
                    column: x => x.updated_by_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_connector_apps_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_connector_apps_updated_by_id",
            table: "connector_apps",
            column: "updated_by_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "connector_apps");
    }
}
