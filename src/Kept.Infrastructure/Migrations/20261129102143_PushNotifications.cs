using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129102143_PushNotifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "notify_outside_hours",
            table: "response_policies",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "notification_settings",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                act_now = table.Column<bool>(type: "boolean", nullable: false),
                needs_you = table.Column<bool>(type: "boolean", nullable: false),
                morning = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_settings", x => x.user_id);
                table.ForeignKey(
                    name: "fk_notification_settings_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_notification_settings_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "notifications",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                body = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                outside_hours = table.Column<bool>(type: "boolean", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notifications", x => x.id);
                table.ForeignKey(
                    name: "fk_notifications_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_notifications_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "push_devices",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                org_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                endpoint = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                p256dh = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                auth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_success_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                failures = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_push_devices", x => x.id);
                table.ForeignKey(
                    name: "fk_push_devices_asp_net_users_user_id",
                    column: x => x.user_id,
                    principalTable: "AspNetUsers",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_push_devices_organisations_org_id",
                    column: x => x.org_id,
                    principalTable: "organisations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "vapid_keys",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                public_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                private_key_ciphertext = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_vapid_keys", x => x.id);
                table.CheckConstraint("ck_vapid_keys_singleton", "id = 1");
            });

        migrationBuilder.CreateIndex(
            name: "ix_notification_settings_org_id",
            table: "notification_settings",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_created_at",
            table: "notifications",
            column: "created_at",
            filter: "sent_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_org_id",
            table: "notifications",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_user_id_key",
            table: "notifications",
            columns: new[] { "user_id", "key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_push_devices_endpoint",
            table: "push_devices",
            column: "endpoint",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_push_devices_org_id",
            table: "push_devices",
            column: "org_id");

        migrationBuilder.CreateIndex(
            name: "ix_push_devices_user_id",
            table: "push_devices",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "notification_settings");

        migrationBuilder.DropTable(
            name: "notifications");

        migrationBuilder.DropTable(
            name: "push_devices");

        migrationBuilder.DropTable(
            name: "vapid_keys");

        migrationBuilder.DropColumn(
            name: "notify_outside_hours",
            table: "response_policies");
    }
}
