using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Existing movie and TV policy rows get a 30-day requester-watch minimum request age (25,920,000,000,000 ticks). The
///     tick default is set here, not in the model, so new rows always store the value the repository writes. No rule row
///     changes: the requester rules are appended disabled at load (README X7).
/// </remarks>
public partial class _20261206052821_AddRequesterWatchSignal : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "RequesterWatchMinimumRequestAgeTicks",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 25920000000000L);

        migrationBuilder.AddColumn<long>(
            name: "RequesterWatchMinimumRequestAgeTicks",
            table: "ScoringPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 25920000000000L);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RequesterWatchMinimumRequestAgeTicks",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "RequesterWatchMinimumRequestAgeTicks",
            table: "ScoringPolicies");
    }
}
