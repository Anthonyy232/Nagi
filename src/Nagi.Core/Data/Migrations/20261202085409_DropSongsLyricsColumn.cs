using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <summary>
///     Kept out of <see cref="MoveEmbeddedLyrics" />: dropping a column on SQLite rebuilds the table in steps that commit
///     one by one, so a crash between them runs this again.
/// </summary>
public partial class DropSongsLyricsColumn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Left by a crash before the rebuilt table replaced Songs.
        migrationBuilder.Sql("DROP TABLE IF EXISTS ef_temp_Songs;");

        migrationBuilder.DropColumn(
            name: "Lyrics",
            table: "Songs");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Lyrics",
            table: "Songs",
            type: "TEXT",
            maxLength: 50000,
            nullable: true);
    }
}
