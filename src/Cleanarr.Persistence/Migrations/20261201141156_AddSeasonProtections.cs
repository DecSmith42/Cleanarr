using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261201141156_AddSeasonProtections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_TvProtections_IsActive_Kind_ExternalId",
            table: "TvProtections");

        migrationBuilder.AddColumn<int>(
            name: "SeasonNumber",
            table: "TvProtections",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_TvProtections_IsActive_Kind_ExternalId_SeasonNumber",
            table: "TvProtections",
            columns: new[] { "IsActive", "Kind", "ExternalId", "SeasonNumber" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_TvProtections_IsActive_Kind_ExternalId_SeasonNumber",
            table: "TvProtections");

        migrationBuilder.DropColumn(
            name: "SeasonNumber",
            table: "TvProtections");

        migrationBuilder.CreateIndex(
            name: "IX_TvProtections_IsActive_Kind_ExternalId",
            table: "TvProtections",
            columns: new[] { "IsActive", "Kind", "ExternalId" });
    }
}
