using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Existing policy rows get request protection off and a 90-day window (77,760,000,000,000 ticks). The tick
///     defaults are set here, not in the model, so new rows always store the value the repository writes.
/// </remarks>
public partial class _20261130120654_AddSeerrRequestProtection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SeerrLatestRequestedUtc",
            table: "TvSnapshots",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeerrLatestRequesterId",
            table: "TvSnapshots",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeerrRequestCount",
            table: "TvSnapshots",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "ProtectRecentlyRequestedSeries",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<long>(
            name: "RecentlyRequestedGracePeriodTicks",
            table: "TvPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 77760000000000L);

        migrationBuilder.AddColumn<bool>(
            name: "ProtectRecentlyRequestedMovies",
            table: "ScoringPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<long>(
            name: "RecentlyRequestedGracePeriodTicks",
            table: "ScoringPolicies",
            type: "INTEGER",
            nullable: false,
            defaultValue: 77760000000000L);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SeerrLatestRequestedUtc",
            table: "RankingSnapshots",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeerrLatestRequesterId",
            table: "RankingSnapshots",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeerrRequestCount",
            table: "RankingSnapshots",
            type: "INTEGER",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SeerrLatestRequestedUtc",
            table: "TvSnapshots");

        migrationBuilder.DropColumn(
            name: "SeerrLatestRequesterId",
            table: "TvSnapshots");

        migrationBuilder.DropColumn(
            name: "SeerrRequestCount",
            table: "TvSnapshots");

        migrationBuilder.DropColumn(
            name: "ProtectRecentlyRequestedSeries",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "RecentlyRequestedGracePeriodTicks",
            table: "TvPolicies");

        migrationBuilder.DropColumn(
            name: "ProtectRecentlyRequestedMovies",
            table: "ScoringPolicies");

        migrationBuilder.DropColumn(
            name: "RecentlyRequestedGracePeriodTicks",
            table: "ScoringPolicies");

        migrationBuilder.DropColumn(
            name: "SeerrLatestRequestedUtc",
            table: "RankingSnapshots");

        migrationBuilder.DropColumn(
            name: "SeerrLatestRequesterId",
            table: "RankingSnapshots");

        migrationBuilder.DropColumn(
            name: "SeerrRequestCount",
            table: "RankingSnapshots");
    }
}
