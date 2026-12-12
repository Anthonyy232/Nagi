using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations
{
    public partial class StripLyricsLanguagePrefix : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE Songs SET Lyrics = CASE
                    WHEN Lyrics GLOB '[A-Za-z][A-Za-z]||*' THEN substr(Lyrics, 5)
                    ELSE substr(Lyrics, 6)
                END
                WHERE Lyrics GLOB '[A-Za-z][A-Za-z]||*' OR Lyrics GLOB '[A-Za-z][A-Za-z][A-Za-z]||*';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
