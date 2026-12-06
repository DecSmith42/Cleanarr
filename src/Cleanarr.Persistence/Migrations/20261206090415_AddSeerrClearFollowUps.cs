using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Design 09 PR 3. Existing movie and TV policy rows get <c>ClearSeerrRecordAfterDeletion</c> false, so no stored
///     version clears. The migration adds no follow-up row; the auditor writes one only right after it records a new
///     Deleted outcome.
///     The follow-up table stores fixed integer codes (none 0) and Seerr's internal media ID, never text.
/// </remarks>
public partial class _20261206090415_AddSeerrClearFollowUps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "ClearSeerrRecordAfterDeletion",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "ClearSeerrRecordAfterDeletion",
            table: "ScoringPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "DeletionAuditFollowUps",
            columns: table => new
            {
                AuditEntryId = table.Column<Guid>(type: "TEXT", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                State = table.Column<int>(type: "INTEGER", nullable: false),
                Reason = table.Column<int>(type: "INTEGER", nullable: true),
                FailureCategory = table.Column<int>(type: "INTEGER", nullable: true),
                SeerrMediaId = table.Column<int>(type: "INTEGER", nullable: true),
                PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                PlannedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                SentUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                CompletedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeletionAuditFollowUps", x => new { x.AuditEntryId, x.Kind });
                table.ForeignKey(
                    name: "FK_DeletionAuditFollowUps_DeletionAudits_AuditEntryId",
                    column: x => x.AuditEntryId,
                    principalTable: "DeletionAudits",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DeletionAuditFollowUps");

        migrationBuilder.DropColumn(
            name: "ClearSeerrRecordAfterDeletion",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "ClearSeerrRecordAfterDeletion",
            table: "ScoringPolicies");
    }
}
