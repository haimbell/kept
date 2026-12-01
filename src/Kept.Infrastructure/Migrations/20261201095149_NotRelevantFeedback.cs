using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kept.Infrastructure.Migrations;

/// <inheritdoc />
/// <summary>Intake feedback "Not mine" is now "Not relevant" (it always dropped the task; it never handed it to anyone).</summary>
public partial class _20261201095149_NotRelevantFeedback : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE incoming_signals SET feedback = 'NotRelevant' WHERE feedback = 'NotMine';");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE incoming_signals SET feedback = 'NotMine' WHERE feedback = 'NotRelevant';");
    }
}
