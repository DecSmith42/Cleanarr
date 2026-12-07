using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     A non-unique index on <c>NotificationEvents.RunId</c>. It changes no data.
/// </remarks>
public partial class _20261207062106_AddNotificationEventRunIdIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_NotificationEvents_RunId",
            table: "NotificationEvents",
            column: "RunId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NotificationEvents_RunId",
            table: "NotificationEvents");
    }
}
