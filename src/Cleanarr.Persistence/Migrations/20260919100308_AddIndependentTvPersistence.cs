using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIndependentTvPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TvIdentityMappings",
                columns: table => new
                {
                    SourceInstance = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SourceKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                    TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    ValidatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvIdentityMappings", x => new { x.SourceInstance, x.SourceKey });
                });

            migrationBuilder.CreateTable(
                name: "TvMetadata",
                columns: table => new
                {
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    ImdbId = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    AudienceRating = table.Column<double>(type: "REAL", nullable: true),
                    AudienceVotes = table.Column<int>(type: "INTEGER", nullable: true),
                    FetchedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvMetadata", x => x.TmdbId);
                });

            migrationBuilder.CreateTable(
                name: "TvPolicies",
                columns: table => new
                {
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ProtectContinuingSeries = table.Column<bool>(type: "INTEGER", nullable: false),
                    LatestAiringGracePeriodTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    RecentlyAddedGracePeriodTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    WatchLookbackWindowTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    DataFreshnessThresholdTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    StorageMeasurementFreshnessThresholdTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    FreeSpaceBufferBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    MinimumVoteCountForRatingConfidence = table.Column<int>(type: "INTEGER", nullable: false),
                    EpisodePlaysNormalizationCap = table.Column<int>(type: "INTEGER", nullable: false),
                    DistinctViewersNormalizationCap = table.Column<int>(type: "INTEGER", nullable: false),
                    NoPlaysNormalizedValue = table.Column<double>(type: "REAL", nullable: false),
                    MaxTimeSinceLastWatchedForNormalizationTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    MaxTimeSinceAddedForNormalizationTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    StorageImpactNormalizationCapBytes = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvPolicies", x => x.Version);
                });

            migrationBuilder.CreateTable(
                name: "TvProtections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ExternalId = table.Column<int>(type: "INTEGER", nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    DisplayLabel = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvProtections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TvMetadataCompanies",
                columns: table => new
                {
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvMetadataCompanies", x => new { x.TmdbId, x.Position });
                    table.ForeignKey(
                        name: "FK_TvMetadataCompanies_TvMetadata_TmdbId",
                        column: x => x.TmdbId,
                        principalTable: "TvMetadata",
                        principalColumn: "TmdbId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvMetadataCredits",
                columns: table => new
                {
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    PersonId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvMetadataCredits", x => new { x.TmdbId, x.Position });
                    table.ForeignKey(
                        name: "FK_TvMetadataCredits_TvMetadata_TmdbId",
                        column: x => x.TmdbId,
                        principalTable: "TvMetadata",
                        principalColumn: "TmdbId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvRuleWeights",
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
                    table.PrimaryKey("PK_TvRuleWeights", x => new { x.PolicyVersion, x.RuleId });
                    table.ForeignKey(
                        name: "FK_TvRuleWeights_TvPolicies_PolicyVersion",
                        column: x => x.PolicyVersion,
                        principalTable: "TvPolicies",
                        principalColumn: "Version",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvRuns",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    StorageFreeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    StorageTotalBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    StorageAsOfUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    RecommendationItemCount = table.Column<int>(type: "INTEGER", nullable: true),
                    RecommendationTotalReclaimedBytes = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvRuns", x => x.Sequence);
                    table.UniqueConstraint("AK_TvRuns_Id", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TvRuns_TvPolicies_PolicyVersion",
                        column: x => x.PolicyVersion,
                        principalTable: "TvPolicies",
                        principalColumn: "Version",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TvRunFailures",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", nullable: false),
                    OccurredUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvRunFailures", x => new { x.RunId, x.Position });
                    table.ForeignKey(
                        name: "FK_TvRunFailures_TvRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "TvRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvSnapshots",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    ImdbId = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Lifecycle = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    StoredFileCount = table.Column<int>(type: "INTEGER", nullable: false),
                    StoredEpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                    StoredBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    LatestAiredUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LatestAddedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    EpisodePlays = table.Column<int>(type: "INTEGER", nullable: true),
                    DistinctViewers = table.Column<int>(type: "INTEGER", nullable: true),
                    LastWatchedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    AudienceRating = table.Column<double>(type: "REAL", nullable: true),
                    AudienceVotes = table.Column<int>(type: "INTEGER", nullable: true),
                    PolicyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    EvaluatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    WatchWindowStartUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    IsEligible = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    TotalScore = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvSnapshots", x => new { x.RunId, x.SonarrId });
                    table.ForeignKey(
                        name: "FK_TvSnapshots_TvRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "TvRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvSnapshotContributions",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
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
                    table.PrimaryKey("PK_TvSnapshotContributions", x => new { x.RunId, x.SonarrId, x.Position });
                    table.ForeignKey(
                        name: "FK_TvSnapshotContributions_TvSnapshots_RunId_SonarrId",
                        columns: x => new { x.RunId, x.SonarrId },
                        principalTable: "TvSnapshots",
                        principalColumns: new[] { "RunId", "SonarrId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvSnapshotCredits",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    PersonId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvSnapshotCredits", x => new { x.RunId, x.SonarrId, x.Position });
                    table.ForeignKey(
                        name: "FK_TvSnapshotCredits_TvSnapshots_RunId_SonarrId",
                        columns: x => new { x.RunId, x.SonarrId },
                        principalTable: "TvSnapshots",
                        principalColumns: new[] { "RunId", "SonarrId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvSnapshotFindings",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Code = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Message = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvSnapshotFindings", x => new { x.RunId, x.SonarrId, x.Stage, x.Position });
                    table.ForeignKey(
                        name: "FK_TvSnapshotFindings_TvSnapshots_RunId_SonarrId",
                        columns: x => new { x.RunId, x.SonarrId },
                        principalTable: "TvSnapshots",
                        principalColumns: new[] { "RunId", "SonarrId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TvSnapshotSourceTimestamps",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SonarrId = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AsOfUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TvSnapshotSourceTimestamps", x => new { x.RunId, x.SonarrId, x.Source });
                    table.ForeignKey(
                        name: "FK_TvSnapshotSourceTimestamps_TvSnapshots_RunId_SonarrId",
                        columns: x => new { x.RunId, x.SonarrId },
                        principalTable: "TvSnapshots",
                        principalColumns: new[] { "RunId", "SonarrId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TvProtections_IsActive_Kind_ExternalId",
                table: "TvProtections",
                columns: new[] { "IsActive", "Kind", "ExternalId" });

            migrationBuilder.CreateIndex(
                name: "IX_TvRuns_PolicyVersion",
                table: "TvRuns",
                column: "PolicyVersion");

            migrationBuilder.CreateIndex(
                name: "IX_TvRuns_Status_StartedUtc",
                table: "TvRuns",
                columns: new[] { "Status", "StartedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TvIdentityMappings");

            migrationBuilder.DropTable(
                name: "TvMetadataCompanies");

            migrationBuilder.DropTable(
                name: "TvMetadataCredits");

            migrationBuilder.DropTable(
                name: "TvProtections");

            migrationBuilder.DropTable(
                name: "TvRuleWeights");

            migrationBuilder.DropTable(
                name: "TvRunFailures");

            migrationBuilder.DropTable(
                name: "TvSnapshotContributions");

            migrationBuilder.DropTable(
                name: "TvSnapshotCredits");

            migrationBuilder.DropTable(
                name: "TvSnapshotFindings");

            migrationBuilder.DropTable(
                name: "TvSnapshotSourceTimestamps");

            migrationBuilder.DropTable(
                name: "TvMetadata");

            migrationBuilder.DropTable(
                name: "TvSnapshots");

            migrationBuilder.DropTable(
                name: "TvRuns");

            migrationBuilder.DropTable(
                name: "TvPolicies");
        }
    }
}
