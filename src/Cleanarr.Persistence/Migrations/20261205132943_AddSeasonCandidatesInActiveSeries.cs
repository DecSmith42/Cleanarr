using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261205132943_AddSeasonCandidatesInActiveSeries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SeasonCandidatesInActiveSeries",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SeasonCandidatesInActiveSeries",
            table: "TvPolicies");
    }
}
