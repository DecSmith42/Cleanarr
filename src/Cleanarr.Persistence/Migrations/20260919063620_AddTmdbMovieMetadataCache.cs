using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTmdbMovieMetadataCache : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TmdbMovieMetadata",
                columns: table => new
                {
                    TmdbMovieId = table.Column<int>(type: "INTEGER", nullable: false),
                    CachedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TmdbMovieMetadata", x => x.TmdbMovieId);
                });

            migrationBuilder.CreateTable(
                name: "TmdbMovieCredits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TmdbMovieId = table.Column<int>(type: "INTEGER", nullable: false),
                    TmdbPersonId = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TmdbMovieCredits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TmdbMovieCredits_TmdbMovieMetadata_TmdbMovieId",
                        column: x => x.TmdbMovieId,
                        principalTable: "TmdbMovieMetadata",
                        principalColumn: "TmdbMovieId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TmdbMovieProductionCompanies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TmdbMovieId = table.Column<int>(type: "INTEGER", nullable: false),
                    TmdbProductionCompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TmdbMovieProductionCompanies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TmdbMovieProductionCompanies_TmdbMovieMetadata_TmdbMovieId",
                        column: x => x.TmdbMovieId,
                        principalTable: "TmdbMovieMetadata",
                        principalColumn: "TmdbMovieId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TmdbMovieCredits_TmdbMovieId_Position",
                table: "TmdbMovieCredits",
                columns: new[] { "TmdbMovieId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_TmdbMovieProductionCompanies_TmdbMovieId_Position",
                table: "TmdbMovieProductionCompanies",
                columns: new[] { "TmdbMovieId", "Position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TmdbMovieCredits");

            migrationBuilder.DropTable(
                name: "TmdbMovieProductionCompanies");

            migrationBuilder.DropTable(
                name: "TmdbMovieMetadata");
        }
    }
}
