using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSnapshotPersonCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RankingSnapshotPersonCredits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TmdbPersonId = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RankingSnapshotPersonCredits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RankingSnapshotPersonCredits_RankingSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "RankingSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RankingSnapshotPersonCredits_SnapshotId_Position",
                table: "RankingSnapshotPersonCredits",
                columns: new[] { "SnapshotId", "Position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RankingSnapshotPersonCredits");
        }
    }
}
