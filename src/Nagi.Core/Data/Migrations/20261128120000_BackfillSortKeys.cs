using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <summary>
///     AddSortKeys and AddSortSong added the sort keys empty; rows saved before them get their keys here.
/// </summary>
public partial class BackfillSortKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE Artists SET SortName = nagi_sort_key(Name) WHERE SortName = '';
            UPDATE Albums SET SortTitle = nagi_sort_key(Title) WHERE SortTitle = '';
            UPDATE Albums SET PrimaryArtistSortName = nagi_sort_key(PrimaryArtistName) WHERE PrimaryArtistSortName = '';
            UPDATE Songs SET SortTitle = nagi_sort_key(Title) WHERE SortTitle = '';
            UPDATE Songs SET PrimaryArtistSortName = nagi_sort_key(PrimaryArtistName) WHERE PrimaryArtistSortName = '';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
