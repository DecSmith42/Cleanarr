using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
/// <remarks>
///     Design 10 PR 2: the notification dispatcher's own four tables, all new and empty. With no settings row the
///     defaults apply. The tables hold enum member names, event keys, numbers and UTC-tick timestamps only: no address,
///     message text, title or response. <c>NotificationEvents.SendId</c> has no foreign key, so retention can keep an
///     unresolved event's row after its send is deleted.
/// </remarks>
public partial class _20261206215507_AddNotifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "NotificationChannels",
            columns: table => new
            {
                Channel = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                FirstEnabledUtc = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationChannels", x => x.Channel);
            });

        migrationBuilder.CreateTable(
            name: "NotificationEvents",
            columns: table => new
            {
                Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Channel = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                EventKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                EventKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                RunId = table.Column<Guid>(type: "TEXT", nullable: true),
                CreatedUtc = table.Column<long>(type: "INTEGER", nullable: false),
                Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                SendId = table.Column<Guid>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationEvents", x => x.Sequence);
            });

        migrationBuilder.CreateTable(
            name: "NotificationSends",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Channel = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                CreatedUtc = table.Column<long>(type: "INTEGER", nullable: false),
                LastAttemptUtc = table.Column<long>(type: "INTEGER", nullable: false),
                NextAttemptUtc = table.Column<long>(type: "INTEGER", nullable: true),
                Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                Status = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                FailureCategory = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                HttpStatus = table.Column<int>(type: "INTEGER", nullable: true),
                SettingsVersion = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationSends", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NotificationSettings",
            columns: table => new
            {
                Version = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                CreatedUtc = table.Column<long>(type: "INTEGER", nullable: false),
                RunDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                RunNeedsAttention = table.Column<bool>(type: "INTEGER", nullable: false),
                RunNeedsAttentionDryRun = table.Column<bool>(type: "INTEGER", nullable: false),
                RunInterrupted = table.Column<bool>(type: "INTEGER", nullable: false),
                RunInterruptedDryRun = table.Column<bool>(type: "INTEGER", nullable: false),
                AutomationPaused = table.Column<bool>(type: "INTEGER", nullable: false),
                AutomationResumed = table.Column<bool>(type: "INTEGER", nullable: false),
                AttemptsNeedReview = table.Column<bool>(type: "INTEGER", nullable: false),
                DryRunResults = table.Column<bool>(type: "INTEGER", nullable: false),
                TelegramEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                WebhookEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                IncludeTitles = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationSettings", x => x.Version);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NotificationEvents_Channel_EventKey",
            table: "NotificationEvents",
            columns: new[] { "Channel", "EventKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NotificationEvents_Channel_Status",
            table: "NotificationEvents",
            columns: new[] { "Channel", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_NotificationEvents_SendId",
            table: "NotificationEvents",
            column: "SendId");

        migrationBuilder.CreateIndex(
            name: "IX_NotificationSends_Channel_CreatedUtc",
            table: "NotificationSends",
            columns: new[] { "Channel", "CreatedUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NotificationSends_Status",
            table: "NotificationSends",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "NotificationChannels");

        migrationBuilder.DropTable(
            name: "NotificationEvents");

        migrationBuilder.DropTable(
            name: "NotificationSends");

        migrationBuilder.DropTable(
            name: "NotificationSettings");
    }
}
