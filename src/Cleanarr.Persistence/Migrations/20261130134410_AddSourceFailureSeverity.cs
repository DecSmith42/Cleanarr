using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Adds the README X3 source-failure severity to movie and TV run failures. Every existing row was recorded
///     before failures were classified, so it is migrated as <c>Blocking</c>. The model has no default, so a new row
///     always stores the severity the repository writes.
/// </remarks>
public partial class _20261130134410_AddSourceFailureSeverity : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Severity",
            table: "TvRunFailures",
            type: "TEXT",
            maxLength: 20,
            nullable: false,
            defaultValue: "Blocking");

        migrationBuilder.AddColumn<string>(
            name: "Severity",
            table: "RankingRunSourceFailures",
            type: "TEXT",
            maxLength: 20,
            nullable: false,
            defaultValue: "Blocking");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Severity",
            table: "TvRunFailures");

        migrationBuilder.DropColumn(
            name: "Severity",
            table: "RankingRunSourceFailures");
    }
}
