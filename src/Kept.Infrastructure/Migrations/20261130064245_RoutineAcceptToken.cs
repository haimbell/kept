using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261130064245_RoutineAcceptToken : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "accept_token_expires_at",
            table: "routines",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "accept_token_hash",
            table: "routines",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_routines_accept_token_hash",
            table: "routines",
            column: "accept_token_hash",
            unique: true,
            filter: "accept_token_hash IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_routines_accept_token_hash",
            table: "routines");

        migrationBuilder.DropColumn(
            name: "accept_token_expires_at",
            table: "routines");

        migrationBuilder.DropColumn(
            name: "accept_token_hash",
            table: "routines");
    }
}
