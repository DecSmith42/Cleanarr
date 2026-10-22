using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeletionAudits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeletionAudits",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ManagerId = table.Column<int>(type: "INTEGER", nullable: false),
                    TmdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Trigger = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    AttemptedUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    RankingRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RankingPolicyVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    RankingTotalScore = table.Column<double>(type: "REAL", nullable: true),
                    RevalidationPolicyVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    DeleteRequestSent = table.Column<bool>(type: "INTEGER", nullable: false),
                    FailureCategory = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletionAudits", x => x.Sequence);
                    table.UniqueConstraint("AK_DeletionAudits_Id", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeletionAuditContributions",
                columns: table => new
                {
                    AuditId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    RuleId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    NormalizedValue = table.Column<double>(type: "REAL", nullable: false),
                    Weight = table.Column<double>(type: "REAL", nullable: false),
                    WeightedValue = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletionAuditContributions", x => new { x.AuditId, x.Position });
                    table.ForeignKey(
                        name: "FK_DeletionAuditContributions_DeletionAudits_AuditId",
                        column: x => x.AuditId,
                        principalTable: "DeletionAudits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DeletionAuditReasons",
                columns: table => new
                {
                    AuditId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletionAuditReasons", x => new { x.AuditId, x.Position });
                    table.ForeignKey(
                        name: "FK_DeletionAuditReasons_DeletionAudits_AuditId",
                        column: x => x.AuditId,
                        principalTable: "DeletionAudits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeletionAudits_AttemptedUtc",
                table: "DeletionAudits",
                column: "AttemptedUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeletionAuditContributions");

            migrationBuilder.DropTable(
                name: "DeletionAuditReasons");

            migrationBuilder.DropTable(
                name: "DeletionAudits");
        }
    }
}
