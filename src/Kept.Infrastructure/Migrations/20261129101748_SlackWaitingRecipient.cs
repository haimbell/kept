using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <summary>
/// The "Slack message waiting" template now assigns to the person who was messaged or mentioned, not the client's CRM
/// account owner. Policies added from it that still have the template's old assignment move to the new one; any the
/// admin changed (another strategy) are left as they are.
/// </summary>
public partial class _20261129101748_SlackWaitingRecipient : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE response_policies
            SET assignment = 'Recipient'
            WHERE template_key = 'slack-waiting' AND source = 'Slack' AND assignment = 'CrmOwner';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE response_policies
            SET assignment = 'CrmOwner'
            WHERE template_key = 'slack-waiting' AND source = 'Slack' AND assignment = 'Recipient';
            """);
    }
}
