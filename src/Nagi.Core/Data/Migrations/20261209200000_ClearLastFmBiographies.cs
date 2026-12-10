using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <summary>
///     Last.fm is no longer a source, so its biographies are cleared for a fresh lookup, and biographies stored before
///     sources were recorded are looked up again so a sourced one can replace them.
/// </summary>
public partial class ClearLastFmBiographies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE Artists
            SET Biography = NULL, BiographySource = NULL, MetadataLastCheckedUtc = NULL
            WHERE BiographySource = 'lastfm'
                OR (BiographySource IS NULL AND (Biography = 'No biography available for this artist.'
                    OR Biography LIKE '<a href="https://www.last.fm%'));
            """);

        migrationBuilder.Sql("""
            UPDATE Artists
            SET MetadataLastCheckedUtc = NULL
            WHERE BiographySource IS NULL AND trim(Biography) <> '';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
