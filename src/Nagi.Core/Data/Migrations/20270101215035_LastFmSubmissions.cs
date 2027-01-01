using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <inheritdoc />
public partial class _20270101215035_LastFmSubmissions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsSubmittedToLastFm",
            table: "ListenHistory",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_PendingLastFm",
            table: "ListenHistory",
            column: "ListenTimestampUtc",
            filter: "\"IsEligibleForScrobbling\" AND NOT \"IsSubmittedToLastFm\"");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_PendingLastFm",
            table: "ListenHistory");

        migrationBuilder.DropColumn(
            name: "IsSubmittedToLastFm",
            table: "ListenHistory");
    }
}
