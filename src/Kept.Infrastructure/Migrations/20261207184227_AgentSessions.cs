using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261207184227_AgentSessions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "agent_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                repo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                branch = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                thread = table.Column<string>(type: "character varying(220)", maxLength: 220, nullable: true),
                client = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                pull_request_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_agent_sessions", x => x.id);
                table.ForeignKey(
                    name: "fk_agent_sessions_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_agent_sessions_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_agent_sessions_work_items_work_item_id",
                    column: x => x.work_item_id,
                    principalTable: "work_items",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_agent_sessions_org_id",
            table: "agent_sessions",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_agent_sessions_user_id_repo_branch",
            table: "agent_sessions",
            columns: new[] { "user_id", "repo", "branch" },
            unique: true,
            filter: "finished_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_agent_sessions_work_item_id",
            table: "agent_sessions",
            column: "work_item_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "agent_sessions");
    }
}
