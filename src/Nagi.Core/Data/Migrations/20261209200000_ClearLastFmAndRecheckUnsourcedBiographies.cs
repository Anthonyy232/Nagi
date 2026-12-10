using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

public partial class ClearLastFmAndRecheckUnsourcedBiographies : Migration
{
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

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
