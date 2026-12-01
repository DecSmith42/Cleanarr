using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Season ranking (design 06 PR 2), in one additive migration. Existing policy rows get season candidates off,
///     specials protected, and season caps of 10 plays, 5 viewers and 20,000,000,000 bytes. These defaults are set here,
///     not in the model, so new rows always store the value the repository writes. Existing policy versions get no
///     season rule rows; the repository appends each season rule disabled when it loads them. Existing runs read back
///     with no season rows and no season diagnostics. No column holds a path or a title.
/// </remarks>
public partial class _20261201131146_AddSeasonRanking : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "DiagBytesSingleSeasonOrDaily",
            table: "TvRuns",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "DiagSeasonsNumberingOnly",
            table: "TvRuns",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "DiagSeasonsPlaysInOneEpisode",
            table: "TvRuns",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "DiagSeasonsSharedFileOnly",
            table: "TvRuns",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "EnableSeasonCandidates",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "ProtectSpecialsFromSeasonCleanup",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<int>(
            name: "SeasonDistinctViewersNormalizationCap",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 5);

        migrationBuilder.AddColumn<int>(
            name: "SeasonEpisodePlaysNormalizationCap",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 10);

        migrationBuilder.AddColumn<long>(
            name: "SeasonStorageImpactNormalizationCapBytes",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 20000000000L);

        migrationBuilder.CreateTable(
            name: "TvSeasonRuleWeights",
            columns: table => new
            {
                PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                RuleId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Weight = table.Column<double>(type: "REAL", nullable: false),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSeasonRuleWeights", x => new { x.PolicyVersion, x.RuleId });
                table.ForeignKey(
                    name: "FK_TvSeasonRuleWeights_TvPolicies_PolicyVersion",
                    column: x => x.PolicyVersion,
                    principalTable: "TvPolicies",
                    principalColumn: "Version",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvSeasonSnapshots",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                SeriesTvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                StoredFileCount = table.Column<int>(type: "INTEGER", nullable: false),
                StoredEpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                StoredBytes = table.Column<long>(type: "INTEGER", nullable: false),
                LatestAiredUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                LatestAddedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                EpisodePlays = table.Column<int>(type: "INTEGER", nullable: true),
                DistinctViewers = table.Column<int>(type: "INTEGER", nullable: true),
                LastWatchedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                WatchWindowStartUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                EvaluatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                IsEligible = table.Column<bool>(type: "INTEGER", nullable: false),
                IsProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                TotalScore = table.Column<double>(type: "REAL", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSeasonSnapshots", x => new { x.RunId, x.SonarrId, x.SeasonNumber });
                table.ForeignKey(
                    name: "FK_TvSeasonSnapshots_TvSnapshots_RunId_SonarrId",
                    columns: x => new { x.RunId, x.SonarrId },
                    principalTable: "TvSnapshots",
                    principalColumns: new[] { "RunId", "SonarrId" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvSeasonSnapshotContributions",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                RuleId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                NormalizedValue = table.Column<double>(type: "REAL", nullable: false),
                Weight = table.Column<double>(type: "REAL", nullable: false),
                WeightedValue = table.Column<double>(type: "REAL", nullable: false),
                Explanation = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSeasonSnapshotContributions", x => new { x.RunId, x.SonarrId, x.SeasonNumber, x.Position });
                table.ForeignKey(
                    name: "FK_TvSeasonSnapshotContributions_TvSeasonSnapshots_RunId_SonarrId_SeasonNumber",
                    columns: x => new { x.RunId, x.SonarrId, x.SeasonNumber },
                    principalTable: "TvSeasonSnapshots",
                    principalColumns: new[] { "RunId", "SonarrId", "SeasonNumber" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvSeasonSnapshotEpisodes",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                EpisodeId = table.Column<int>(type: "INTEGER", nullable: false),
                EpisodeFileId = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSeasonSnapshotEpisodes", x => new { x.RunId, x.SonarrId, x.SeasonNumber, x.EpisodeId });
                table.ForeignKey(
                    name: "FK_TvSeasonSnapshotEpisodes_TvSeasonSnapshots_RunId_SonarrId_SeasonNumber",
                    columns: x => new { x.RunId, x.SonarrId, x.SeasonNumber },
                    principalTable: "TvSeasonSnapshots",
                    principalColumns: new[] { "RunId", "SonarrId", "SeasonNumber" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvSeasonSnapshotFiles",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                EpisodeFileId = table.Column<int>(type: "INTEGER", nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSeasonSnapshotFiles", x => new { x.RunId, x.SonarrId, x.SeasonNumber, x.EpisodeFileId });
                table.ForeignKey(
                    name: "FK_TvSeasonSnapshotFiles_TvSeasonSnapshots_RunId_SonarrId_SeasonNumber",
                    columns: x => new { x.RunId, x.SonarrId, x.SeasonNumber },
                    principalTable: "TvSeasonSnapshots",
                    principalColumns: new[] { "RunId", "SonarrId", "SeasonNumber" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TvSeasonSnapshotFindings",
            columns: table => new
            {
                RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                Stage = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Code = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Message = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TvSeasonSnapshotFindings", x => new { x.RunId, x.SonarrId, x.SeasonNumber, x.Stage, x.Position });
                table.ForeignKey(
                    name: "FK_TvSeasonSnapshotFindings_TvSeasonSnapshots_RunId_SonarrId_SeasonNumber",
                    columns: x => new { x.RunId, x.SonarrId, x.SeasonNumber },
                    principalTable: "TvSeasonSnapshots",
                    principalColumns: new[] { "RunId", "SonarrId", "SeasonNumber" },
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TvSeasonRuleWeights");

        migrationBuilder.DropTable(
            name: "TvSeasonSnapshotContributions");

        migrationBuilder.DropTable(
            name: "TvSeasonSnapshotEpisodes");

        migrationBuilder.DropTable(
            name: "TvSeasonSnapshotFiles");

        migrationBuilder.DropTable(
            name: "TvSeasonSnapshotFindings");

        migrationBuilder.DropTable(
            name: "TvSeasonSnapshots");

        migrationBuilder.DropColumn(
            name: "DiagBytesSingleSeasonOrDaily",
            table: "TvRuns");

        migrationBuilder.DropColumn(
            name: "DiagSeasonsNumberingOnly",
            table: "TvRuns");

        migrationBuilder.DropColumn(
            name: "DiagSeasonsPlaysInOneEpisode",
            table: "TvRuns");

        migrationBuilder.DropColumn(
            name: "DiagSeasonsSharedFileOnly",
            table: "TvRuns");

        migrationBuilder.DropColumn(
            name: "EnableSeasonCandidates",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "ProtectSpecialsFromSeasonCleanup",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "SeasonDistinctViewersNormalizationCap",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "SeasonEpisodePlaysNormalizationCap",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "SeasonStorageImpactNormalizationCapBytes",
            table: "TvPolicies");
    }
}
