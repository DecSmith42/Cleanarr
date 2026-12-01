using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261201104316_AddAutomatedCleanup : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AutomationPolicyVersion",
            table: "DeletionAudits",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "AutomationRunId",
            table: "DeletionAudits",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AutomationControlEvents",
            columns: table => new
            {
                Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Paused = table.Column<bool>(type: "INTEGER", nullable: false),
                ChangedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AutomationControlEvents", x => x.Sequence);
            });

        migrationBuilder.CreateTable(
            name: "AutomationRuns",
            columns: table => new
            {
                Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Library = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                Mode = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                Trigger = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                StopReason = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                SkipReason = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                SkipDetail = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                Warnings = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                AutomationPolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                RankingRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                RankingPolicyVersion = table.Column<int>(type: "INTEGER", nullable: true),
                MaxItemsPerRun = table.Column<int>(type: "INTEGER", nullable: false),
                MaxBytesPerRun = table.Column<long>(type: "INTEGER", nullable: true),
                TargetFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                StartedUtc = table.Column<long>(type: "INTEGER", nullable: false),
                CompletedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                StartFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                StartTotalBytes = table.Column<long>(type: "INTEGER", nullable: true),
                StartMeasuredUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                EndFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                ItemsPlanned = table.Column<int>(type: "INTEGER", nullable: false),
                ItemsDeleted = table.Column<int>(type: "INTEGER", nullable: false),
                ExpectedBytesDeleted = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AutomationRuns", x => x.Sequence);
                table.UniqueConstraint("AK_AutomationRuns_Id", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DeletionAuditReviews",
            columns: table => new
            {
                AuditId = table.Column<Guid>(type: "TEXT", nullable: false),
                ReviewedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Resolution = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeletionAuditReviews", x => x.AuditId);
            });

        migrationBuilder.CreateTable(
            name: "MovieAutomationPolicies",
            columns: table => new
            {
                Version = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Mode = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                MaxItemsPerRun = table.Column<int>(type: "INTEGER", nullable: false),
                MaxBytesPerRun = table.Column<long>(type: "INTEGER", nullable: true),
                TargetFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                MinimumGapTicks = table.Column<long>(type: "INTEGER", nullable: false),
                ApprovedRankingPolicyVersion = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MovieAutomationPolicies", x => x.Version);
            });

        migrationBuilder.CreateTable(
            name: "TvAutomationPolicies",
            columns: table => new
            {
                Version = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Mode = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                MaxItemsPerRun = table.Column<int>(type: "INTEGER", nullable: false),
                MaxBytesPerRun = table.Column<long>(type: "INTEGER", nullable: true),
                TargetFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                MinimumGapTicks = table.Column<long>(type: "INTEGER", nullable: false),
                ApprovedRankingPolicyVersion = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvAutomationPolicies", x => x.Version);
            });

        migrationBuilder.CreateTable(
            name: "AutomationRunItems",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                MediaKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                ManagerId = table.Column<int>(type: "INTEGER", nullable: false),
                TmdbId = table.Column<int>(type: "INTEGER", nullable: true),
                TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                ExpectedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                CumulativeExpectedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                RankingScore = table.Column<double>(type: "REAL", nullable: false),
                Outcome = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                DeletionAuditId = table.Column<Guid>(type: "TEXT", nullable: true),
                FreeBytesAfter = table.Column<long>(type: "INTEGER", nullable: true),
                ProjectedFreeBytesAfter = table.Column<long>(type: "INTEGER", nullable: true),
                RecordedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AutomationRunItems", x => new { x.RunId, x.Position });
                table.ForeignKey(
                    name: "FK_AutomationRunItems_AutomationRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "AutomationRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "AutomationRunReviews",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                AcknowledgedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AutomationRunReviews", x => x.RunId);
                table.ForeignKey(
                    name: "FK_AutomationRunReviews_AutomationRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "AutomationRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "AutomationRunItemReasons",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Index = table.Column<int>(type: "INTEGER", nullable: false),
                Reason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AutomationRunItemReasons", x => new { x.RunId, x.Position, x.Index });
                table.ForeignKey(
                    name: "FK_AutomationRunItemReasons_AutomationRunItems_RunId_Position",
                    columns: x => new { x.RunId, x.Position },
                    principalTable: "AutomationRunItems",
                    principalColumns: new[] { "RunId", "Position" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DeletionAudits_MediaKind_Outcome_DeleteRequestSent",
            table: "DeletionAudits",
            columns: new[] { "MediaKind", "Outcome", "DeleteRequestSent" });

        migrationBuilder.CreateIndex(
            name: "IX_DeletionAudits_MediaKind_TmdbId",
            table: "DeletionAudits",
            columns: new[] { "MediaKind", "TmdbId" });

        migrationBuilder.CreateIndex(
            name: "IX_DeletionAudits_MediaKind_TvdbId",
            table: "DeletionAudits",
            columns: new[] { "MediaKind", "TvdbId" });

        migrationBuilder.CreateIndex(
            name: "IX_AutomationRuns_Library_Mode_StartedUtc",
            table: "AutomationRuns",
            columns: new[] { "Library", "Mode", "StartedUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_AutomationRuns_Status",
            table: "AutomationRuns",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AutomationControlEvents");

        migrationBuilder.DropTable(
            name: "AutomationRunItemReasons");

        migrationBuilder.DropTable(
            name: "AutomationRunReviews");

        migrationBuilder.DropTable(
            name: "DeletionAuditReviews");

        migrationBuilder.DropTable(
            name: "MovieAutomationPolicies");

        migrationBuilder.DropTable(
            name: "TvAutomationPolicies");

        migrationBuilder.DropTable(
            name: "AutomationRunItems");

        migrationBuilder.DropTable(
            name: "AutomationRuns");

        migrationBuilder.DropIndex(
            name: "IX_DeletionAudits_MediaKind_Outcome_DeleteRequestSent",
            table: "DeletionAudits");

        migrationBuilder.DropIndex(
            name: "IX_DeletionAudits_MediaKind_TmdbId",
            table: "DeletionAudits");

        migrationBuilder.DropIndex(
            name: "IX_DeletionAudits_MediaKind_TvdbId",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "AutomationPolicyVersion",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "AutomationRunId",
            table: "DeletionAudits");
    }
}
