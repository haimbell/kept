using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129093721_SetupTeam : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "setup_team_id",
            table: "AspNetUsers",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_asp_net_users_setup_team_id",
            table: "AspNetUsers",
            column: "setup_team_id");

        migrationBuilder.AddForeignKey(
            name: "fk_asp_net_users_teams_setup_team_id",
            table: "AspNetUsers",
            column: "setup_team_id",
            principalTable: "teams",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_asp_net_users_teams_setup_team_id",
            table: "AspNetUsers");

        migrationBuilder.DropIndex(
            name: "ix_asp_net_users_setup_team_id",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "setup_team_id",
            table: "AspNetUsers");
    }
}
