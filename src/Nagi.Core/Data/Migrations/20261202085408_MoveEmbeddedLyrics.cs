using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <summary>
///     Lyrics made song rows long enough to spill onto overflow pages, which every scan of the songs table read.
/// </summary>
public partial class MoveEmbeddedLyrics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EmbeddedLyrics",
            columns: table => new
            {
                SongId = table.Column<Guid>(type: "TEXT", nullable: false),
                Text = table.Column<string>(type: "TEXT", maxLength: 50000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EmbeddedLyrics", x => x.SongId);
                table.ForeignKey(
                    name: "FK_EmbeddedLyrics_Songs_SongId",
                    column: x => x.SongId,
                    principalTable: "Songs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.Sql("INSERT INTO EmbeddedLyrics (SongId, Text) SELECT Id, Lyrics FROM Songs WHERE Lyrics <> '';");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE Songs SET Lyrics = (SELECT Text FROM EmbeddedLyrics WHERE SongId = Songs.Id);");

        migrationBuilder.DropTable(
            name: "EmbeddedLyrics");
    }
}
