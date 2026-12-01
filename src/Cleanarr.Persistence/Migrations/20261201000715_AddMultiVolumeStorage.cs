using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Multi-volume storage (design 07), in one additive migration: a nullable storage layout fingerprint on movie and
///     TV runs, one allocation row per snapshot of a volume-mode run, and per-volume run measurements. Existing rows are
///     untouched and not backfilled, so every earlier run reads back with no fingerprint and no allocations. No column
///     holds a path.
/// </remarks>
public partial class _20261201000715_AddMultiVolumeStorage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "StorageLayoutFingerprint",
            table: "TvRuns",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "StorageLayoutFingerprint",
            table: "RankingRuns",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "RankingRunVolumeMeasurements",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                VolumeName = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                GroupName = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                Status = table.Column<int>(type: "INTEGER", nullable: false),
                FailureCategory = table.Column<int>(type: "INTEGER", nullable: true),
                FreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                TotalBytes = table.Column<long>(type: "INTEGER", nullable: true),
                AsOfUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                RecommendationItemCount = table.Column<int>(type: "INTEGER", nullable: true),
                RecommendationReclaimedBytes = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RankingRunVolumeMeasurements", x => x.Id);
                table.ForeignKey(
                    name: "FK_RankingRunVolumeMeasurements_RankingRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "RankingRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "RankingSnapshotStorageAllocations",
            columns: table => new
            {
                SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                Code = table.Column<int>(type: "INTEGER", nullable: false),
                VolumeName = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RankingSnapshotStorageAllocations", x => x.SnapshotId);
                table.ForeignKey(
                    name: "FK_RankingSnapshotStorageAllocations_RankingSnapshots_SnapshotId",
                    column: x => x.SnapshotId,
                    principalTable: "RankingSnapshots",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvRunVolumeMeasurements",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                VolumeName = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                GroupName = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                Status = table.Column<int>(type: "INTEGER", nullable: false),
                FailureCategory = table.Column<int>(type: "INTEGER", nullable: true),
                FreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                TotalBytes = table.Column<long>(type: "INTEGER", nullable: true),
                AsOfUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                RecommendationItemCount = table.Column<int>(type: "INTEGER", nullable: true),
                RecommendationReclaimedBytes = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvRunVolumeMeasurements", x => x.Id);
                table.ForeignKey(
                    name: "FK_TvRunVolumeMeasurements_TvRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "TvRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvSnapshotStorageAllocations",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                Code = table.Column<int>(type: "INTEGER", nullable: false),
                VolumeName = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSnapshotStorageAllocations", x => new { x.RunId, x.SonarrId });
                table.ForeignKey(
                    name: "FK_TvSnapshotStorageAllocations_TvSnapshots_RunId_SonarrId",
                    columns: x => new { x.RunId, x.SonarrId },
                    principalTable: "TvSnapshots",
                    principalColumns: new[] { "RunId", "SonarrId" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RankingRunVolumeMeasurements_RunId_VolumeName",
            table: "RankingRunVolumeMeasurements",
            columns: new[] { "RunId", "VolumeName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_TvRunVolumeMeasurements_RunId_VolumeName",
            table: "TvRunVolumeMeasurements",
            columns: new[] { "RunId", "VolumeName" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RankingRunVolumeMeasurements");

        migrationBuilder.DropTable(
            name: "RankingSnapshotStorageAllocations");

        migrationBuilder.DropTable(
            name: "TvRunVolumeMeasurements");

        migrationBuilder.DropTable(
            name: "TvSnapshotStorageAllocations");

        migrationBuilder.DropColumn(
            name: "StorageLayoutFingerprint",
            table: "TvRuns");

        migrationBuilder.DropColumn(
            name: "StorageLayoutFingerprint",
            table: "RankingRuns");
    }
}
