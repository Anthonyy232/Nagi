using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <inheritdoc />
public partial class DropListenHistoryIsScrobbled : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_IsScrobbled",
            table: "ListenHistory");

        migrationBuilder.DropColumn(
            name: "IsScrobbled",
            table: "ListenHistory");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsScrobbled",
            table: "ListenHistory",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_IsScrobbled",
            table: "ListenHistory",
            column: "IsScrobbled");
    }
}
