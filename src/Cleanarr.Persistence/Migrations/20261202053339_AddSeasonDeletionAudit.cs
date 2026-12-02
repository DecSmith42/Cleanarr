using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanarr.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261202053339_AddSeasonDeletionAudit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "MonitoringChoice",
            table: "DeletionAudits",
            type: "TEXT",
            maxLength: 30,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PostCheckNewFileCount",
            table: "DeletionAudits",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PostCheckRemainingFileCount",
            table: "DeletionAudits",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "RecycleBinConfigured",
            table: "DeletionAudits",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeasonNumber",
            table: "DeletionAudits",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "SonarrAutoUnmonitor",
            table: "DeletionAudits",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "DeletionAuditSteps",
            columns: table => new
            {
                AuditId = table.Column<Guid>(type: "TEXT", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                EpisodeFileId = table.Column<int>(type: "INTEGER", nullable: true),
                EpisodeCount = table.Column<int>(type: "INTEGER", nullable: true),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                State = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                FailureCategory = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeletionAuditSteps", x => new { x.AuditId, x.Position });
                table.ForeignKey(
                    name: "FK_DeletionAuditSteps_DeletionAudits_AuditId",
                    column: x => x.AuditId,
                    principalTable: "DeletionAudits",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DeletionAuditSteps");

        migrationBuilder.DropColumn(
            name: "MonitoringChoice",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "PostCheckNewFileCount",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "PostCheckRemainingFileCount",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "RecycleBinConfigured",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "SeasonNumber",
            table: "DeletionAudits");

        migrationBuilder.DropColumn(
            name: "SonarrAutoUnmonitor",
            table: "DeletionAudits");
    }
}
