using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129043710_M3ClientTiers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "client_tier_assignments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                tier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                set_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_client_tier_assignments", x => x.id);
                table.ForeignKey(
                    name: "fk_client_tier_assignments_asp_net_users_set_by_user_id",
                    column: x => x.set_by_user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_client_tier_assignments_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "client_tiers",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                colour = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                position = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_client_tiers", x => x.id);
                table.ForeignKey(
                    name: "fk_client_tiers_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_client_tier_assignments_org_id_company_external_id",
            table: "client_tier_assignments",
            columns: new[] { "org_id", "company_external_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_client_tier_assignments_set_by_user_id",
            table: "client_tier_assignments",
            column: "set_by_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_client_tiers_org_id_name",
            table: "client_tiers",
            columns: new[] { "org_id", "name" },
            unique: true);

        // Every existing org starts with Key, Standard and Other (setup seeds them for new orgs), and keeps any tier
        // name its rules, policies or CRM records already use, as a custom tier after those three.
        migrationBuilder.Sql("""
            INSERT INTO client_tiers (id, org_id, name, colour, position)
            SELECT gen_random_uuid(), o.id, d.name, d.colour, d.position
            FROM organisations o
            CROSS JOIN (VALUES ('Key', 'accent', 0), ('Standard', 'blue', 1), ('Other', 'neutral', 2)) AS d(name, colour, position);

            INSERT INTO client_tiers (id, org_id, name, colour, position)
            SELECT gen_random_uuid(), u.org_id, u.name, 'violet', 2 + ROW_NUMBER() OVER (PARTITION BY u.org_id ORDER BY u.name)
            FROM (
                SELECT org_id, tier AS name FROM client_tier_rules
                UNION SELECT org_id, client_tier FROM response_policies WHERE client_tier IS NOT NULL
                UNION SELECT org_id, tier FROM crm_records WHERE tier IS NOT NULL
            ) u
            WHERE NOT EXISTS (SELECT 1 FROM client_tiers t WHERE t.org_id = u.org_id AND t.name = u.name);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "client_tier_assignments");

        migrationBuilder.DropTable(
            name: "client_tiers");
    }
}
