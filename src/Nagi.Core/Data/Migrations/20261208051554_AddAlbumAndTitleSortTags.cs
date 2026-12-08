using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <inheritdoc />
public partial class AddAlbumAndTitleSortTags : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "TaggedSortTitle",
            table: "Songs",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TaggedSortTitle",
            table: "Albums",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SortName",
            table: "AlbumArtists",
            type: "TEXT",
            maxLength: 500,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "TaggedSortTitle",
            table: "Songs");

        migrationBuilder.DropColumn(
            name: "TaggedSortTitle",
            table: "Albums");

        migrationBuilder.DropColumn(
            name: "SortName",
            table: "AlbumArtists");
    }
}
