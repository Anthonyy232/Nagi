using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <inheritdoc />
public partial class OptimizeLibraryAndHistoryIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Songs_AlbumId",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_ArtistName",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_DirectoryPath",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_FolderId",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_IsLoved",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_LastPlayedDate",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_PlayCount",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_SortTitle_PrimaryArtistSortName_Id",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_Title_PrimaryArtistName_Id",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_TotalListenTimeTicks",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_SongArtists_SongId_Order",
            table: "SongArtists");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_ContextType_ContextId",
            table: "ListenHistory");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_ListenTimestampUtc_SongId",
            table: "ListenHistory");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_SongId",
            table: "ListenHistory");

        migrationBuilder.DropIndex(
            name: "IX_AlbumArtists_AlbumId_Order",
            table: "AlbumArtists");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_Bpm_PrimaryArtistSortName",
            table: "Songs",
            columns: new[] { "Bpm", "PrimaryArtistSortName" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_DurationTicks",
            table: "Songs",
            column: "DurationTicks");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FileCreatedDate",
            table: "Songs",
            column: "FileCreatedDate");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FileModifiedDate",
            table: "Songs",
            column: "FileModifiedDate");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_LastPlayedDate_PrimaryArtistSortName",
            table: "Songs",
            columns: new[] { "LastPlayedDate", "PrimaryArtistSortName" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_PendingFavorites",
            table: "Songs",
            column: "FolderId",
            filter: "\"IsLovedSyncPending\"");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_PlayCount_IsLoved",
            table: "Songs",
            columns: new[] { "PlayCount", "IsLoved" },
            filter: "\"IsLoved\"");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_PlayCount_PrimaryArtistSortName",
            table: "Songs",
            columns: new[] { "PlayCount", "PrimaryArtistSortName" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_ServerSongs",
            table: "Songs",
            column: "Id",
            unique: true,
            filter: "\"RemoteId\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_Title_PrimaryArtistName_Id_DurationTicks",
            table: "Songs",
            columns: new[] { "Title", "PrimaryArtistName", "Id", "DurationTicks" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_TitleSearch",
            table: "Songs",
            columns: new[] { "SortTitle", "PrimaryArtistSortName", "Id", "Title", "ArtistName", "Year", "AlbumId" });

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_ContextStats",
            table: "ListenHistory",
            columns: new[] { "ContextType", "ContextId", "IsEligibleForScrobbling", "EndReason" });

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_PendingListenBrainz",
            table: "ListenHistory",
            column: "ListenTimestampUtc",
            filter: "\"IsEligibleForScrobbling\" AND NOT \"IsSubmittedToListenBrainz\"");

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_PendingServer",
            table: "ListenHistory",
            column: "ListenTimestampUtc",
            filter: "\"IsEligibleForScrobbling\" AND NOT \"IsSubmittedToServer\"");

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_SongStats",
            table: "ListenHistory",
            columns: new[] { "SongId", "IsEligibleForScrobbling", "EndReason", "ListenDurationTicks" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Songs_Bpm_PrimaryArtistSortName",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_DurationTicks",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_FileCreatedDate",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_FileModifiedDate",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_LastPlayedDate_PrimaryArtistSortName",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_PendingFavorites",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_PlayCount_IsLoved",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_PlayCount_PrimaryArtistSortName",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_ServerSongs",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_Title_PrimaryArtistName_Id_DurationTicks",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_Songs_TitleSearch",
            table: "Songs");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_ContextStats",
            table: "ListenHistory");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_PendingListenBrainz",
            table: "ListenHistory");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_PendingServer",
            table: "ListenHistory");

        migrationBuilder.DropIndex(
            name: "IX_ListenHistory_SongStats",
            table: "ListenHistory");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_AlbumId",
            table: "Songs",
            column: "AlbumId");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_ArtistName",
            table: "Songs",
            column: "ArtistName");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_DirectoryPath",
            table: "Songs",
            column: "DirectoryPath");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FolderId",
            table: "Songs",
            column: "FolderId");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_IsLoved",
            table: "Songs",
            column: "IsLoved");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_LastPlayedDate",
            table: "Songs",
            column: "LastPlayedDate");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_PlayCount",
            table: "Songs",
            column: "PlayCount");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_SortTitle_PrimaryArtistSortName_Id",
            table: "Songs",
            columns: new[] { "SortTitle", "PrimaryArtistSortName", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_Title_PrimaryArtistName_Id",
            table: "Songs",
            columns: new[] { "Title", "PrimaryArtistName", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_TotalListenTimeTicks",
            table: "Songs",
            column: "TotalListenTimeTicks");

        migrationBuilder.CreateIndex(
            name: "IX_SongArtists_SongId_Order",
            table: "SongArtists",
            columns: new[] { "SongId", "Order" });

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_ContextType_ContextId",
            table: "ListenHistory",
            columns: new[] { "ContextType", "ContextId" });

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_ListenTimestampUtc_SongId",
            table: "ListenHistory",
            columns: new[] { "ListenTimestampUtc", "SongId" });

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_SongId",
            table: "ListenHistory",
            column: "SongId");

        migrationBuilder.CreateIndex(
            name: "IX_AlbumArtists_AlbumId_Order",
            table: "AlbumArtists",
            columns: new[] { "AlbumId", "Order" });
    }
}
