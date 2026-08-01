using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MovieIdentityMappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    SourceId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    ImdbId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    RadarrId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexRatingKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Confidence = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    LastVerifiedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MovieIdentityMappings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DisplayLabel = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RankingRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CompletedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    StorageFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    StorageTotalBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    StorageAsOfUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    RecommendationItemCount = table.Column<int>(type: "INTEGER", nullable: true),
                    RecommendationTotalReclaimedBytes = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RankingSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    ImdbId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    MovieTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ReleaseYear = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexRatingKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    IsEligible = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    ScorePolicyVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    ScoreCalculatedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ReclaimableBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    LastWatchedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DistinctViewersInLookback = table.Column<int>(type: "INTEGER", nullable: true),
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CalculatedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingSnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScoringPolicies",
                columns: table => new
                {
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PostReleaseGracePeriodTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    WatchLookbackWindowTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    DataFreshnessThresholdTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    RecentlyAddedGracePeriodTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    FreeSpaceBufferBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ProtectRadarrListMovies = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScoringPolicies", x => x.Version);
                });

            migrationBuilder.CreateTable(
                name: "RankingRunSourceFailures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    OccurredUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingRunSourceFailures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RankingRunSourceFailures_RankingRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "RankingRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RankingSnapshotEligibilityFindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Explanation = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingSnapshotEligibilityFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RankingSnapshotEligibilityFindings_RankingSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "RankingSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RankingSnapshotProtectionFindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Explanation = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingSnapshotProtectionFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RankingSnapshotProtectionFindings_RankingSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "RankingSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RankingSnapshotScoreContributions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RuleId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    NormalizedValue = table.Column<double>(type: "REAL", nullable: false),
                    Weight = table.Column<double>(type: "REAL", nullable: false),
                    Explanation = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingSnapshotScoreContributions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RankingSnapshotScoreContributions_RankingSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "RankingSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RankingSnapshotSourceTimestamps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceName = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    TimestampUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingSnapshotSourceTimestamps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RankingSnapshotSourceTimestamps_RankingSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "RankingSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScoringRuleWeights",
                columns: table => new
                {
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    RuleId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Weight = table.Column<double>(type: "REAL", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScoringRuleWeights", x => new { x.PolicyVersion, x.RuleId });
                    table.ForeignKey(
                        name: "FK_ScoringRuleWeights_ScoringPolicies_PolicyVersion",
                        column: x => x.PolicyVersion,
                        principalTable: "ScoringPolicies",
                        principalColumn: "Version",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MovieIdentityMappings_Source_SourceId",
                table: "MovieIdentityMappings",
                columns: new[] { "Source", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionRules_IsActive",
                table: "ProtectionRules",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionRules_Reason_ExternalId_Role",
                table: "ProtectionRules",
                columns: new[] { "Reason", "ExternalId", "Role" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RankingRuns_StartedUtc",
                table: "RankingRuns",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_RankingRunSourceFailures_RunId",
                table: "RankingRunSourceFailures",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshotEligibilityFindings_SnapshotId",
                table: "RankingSnapshotEligibilityFindings",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshotProtectionFindings_SnapshotId",
                table: "RankingSnapshotProtectionFindings",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshots_CalculatedAtUtc",
                table: "RankingSnapshots",
                column: "CalculatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshots_RunId",
                table: "RankingSnapshots",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshots_TmdbId",
                table: "RankingSnapshots",
                column: "TmdbId");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshotScoreContributions_SnapshotId",
                table: "RankingSnapshotScoreContributions",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshotSourceTimestamps_SnapshotId",
                table: "RankingSnapshotSourceTimestamps",
                column: "SnapshotId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MovieIdentityMappings");

            migrationBuilder.DropTable(
                name: "ProtectionRules");

            migrationBuilder.DropTable(
                name: "RankingRunSourceFailures");

            migrationBuilder.DropTable(
                name: "RankingSnapshotEligibilityFindings");

            migrationBuilder.DropTable(
                name: "RankingSnapshotProtectionFindings");

            migrationBuilder.DropTable(
                name: "RankingSnapshotScoreContributions");

            migrationBuilder.DropTable(
                name: "RankingSnapshotSourceTimestamps");

            migrationBuilder.DropTable(
                name: "ScoringRuleWeights");

            migrationBuilder.DropTable(
                name: "RankingRuns");

            migrationBuilder.DropTable(
                name: "RankingSnapshots");

            migrationBuilder.DropTable(
                name: "ScoringPolicies");
        }
    }
}
