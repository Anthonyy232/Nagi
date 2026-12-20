using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nagi.Core.Data.Migrations;

/// <inheritdoc />
public partial class _20261219181136_Nagi3 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Albums",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                SortTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                TaggedSortTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                Year = table.Column<int>(type: "INTEGER", nullable: true),
                CoverArtUri = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                CoverArtLastCheckedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                ArtistName = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                PrimaryArtistName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                PrimaryArtistSortName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Albums", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Artists",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                SortName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                Biography = table.Column<string>(type: "TEXT", maxLength: 50000, nullable: true),
                BiographySource = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                LocalImageCachePath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                ImageModifiedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                MetadataLastCheckedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                MusicBrainzId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Artists", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Folders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                Path = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false, collation: "NOCASE"),
                LastModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                ParentFolderId = table.Column<Guid>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Folders", x => x.Id);
                table.ForeignKey(
                    name: "FK_Folders_Folders_ParentFolderId",
                    column: x => x.ParentFolderId,
                    principalTable: "Folders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Genres",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, collation: "NOCASE")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Genres", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SmartPlaylists",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                DateCreated = table.Column<DateTime>(type: "TEXT", nullable: false),
                DateModified = table.Column<DateTime>(type: "TEXT", nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 5000, nullable: true),
                CoverImageUri = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                MatchAllRules = table.Column<bool>(type: "INTEGER", nullable: false),
                SortOrder = table.Column<string>(type: "TEXT", nullable: false),
                SortTag = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                IsPinned = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SmartPlaylists", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AlbumArtists",
            columns: table => new
            {
                AlbumId = table.Column<Guid>(type: "TEXT", nullable: false),
                ArtistId = table.Column<Guid>(type: "TEXT", nullable: false),
                Order = table.Column<int>(type: "INTEGER", nullable: false),
                SortName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AlbumArtists", x => new { x.AlbumId, x.ArtistId });
                table.ForeignKey(
                    name: "FK_AlbumArtists_Albums_AlbumId",
                    column: x => x.AlbumId,
                    principalTable: "Albums",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AlbumArtists_Artists_ArtistId",
                    column: x => x.ArtistId,
                    principalTable: "Artists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MusicServers",
            columns: table => new
            {
                FolderId = table.Column<Guid>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                BaseUrl = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                UserName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, collation: "NOCASE"),
                UserId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                UsesApiKey = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MusicServers", x => x.FolderId);
                table.ForeignKey(
                    name: "FK_MusicServers_Folders_FolderId",
                    column: x => x.FolderId,
                    principalTable: "Folders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Playlists",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                DateCreated = table.Column<DateTime>(type: "TEXT", nullable: false),
                DateModified = table.Column<DateTime>(type: "TEXT", nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 5000, nullable: true),
                CoverImageUri = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                ServerFolderId = table.Column<Guid>(type: "TEXT", nullable: true),
                RemoteId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Playlists", x => x.Id);
                table.ForeignKey(
                    name: "FK_Playlists_Folders_ServerFolderId",
                    column: x => x.ServerFolderId,
                    principalTable: "Folders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Songs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                SortTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE"),
                TaggedSortTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                AlbumId = table.Column<Guid>(type: "TEXT", nullable: true),
                Composer = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                FolderId = table.Column<Guid>(type: "TEXT", nullable: false),
                DurationTicks = table.Column<long>(type: "INTEGER", nullable: false),
                AlbumArtUriFromTrack = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                FilePath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false, collation: "NOCASE"),
                RemoteId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                RemoteHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                RemoteCoverArtId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                IsLovedSyncPending = table.Column<bool>(type: "INTEGER", nullable: false),
                DirectoryPath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false, collation: "NOCASE"),
                Year = table.Column<int>(type: "INTEGER", nullable: true),
                TrackNumber = table.Column<int>(type: "INTEGER", nullable: true),
                TrackCount = table.Column<int>(type: "INTEGER", nullable: true),
                DiscNumber = table.Column<int>(type: "INTEGER", nullable: true),
                DiscCount = table.Column<int>(type: "INTEGER", nullable: true),
                SampleRate = table.Column<int>(type: "INTEGER", nullable: true),
                Bitrate = table.Column<int>(type: "INTEGER", nullable: true),
                Channels = table.Column<int>(type: "INTEGER", nullable: true),
                DateAddedToLibrary = table.Column<DateTime>(type: "TEXT", nullable: true),
                FileCreatedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                FileModifiedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                LightSwatchId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                DarkSwatchId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                Rating = table.Column<int>(type: "INTEGER", nullable: true),
                IsLoved = table.Column<bool>(type: "INTEGER", nullable: false),
                PlayCount = table.Column<int>(type: "INTEGER", nullable: false),
                SkipCount = table.Column<int>(type: "INTEGER", nullable: false),
                LastPlayedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                TotalListenTimeTicks = table.Column<long>(type: "INTEGER", nullable: false),
                LrcFilePath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                LyricsLastCheckedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                Bpm = table.Column<double>(type: "REAL", nullable: true),
                ReplayGainTrackGain = table.Column<double>(type: "REAL", nullable: true),
                ReplayGainTrackPeak = table.Column<double>(type: "REAL", nullable: true),
                Grouping = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                Copyright = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Comment = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Conductor = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                MusicBrainzTrackId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                MusicBrainzReleaseId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                MusicBrainzReleaseGroupId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                Tags = table.Column<string>(type: "TEXT", nullable: true),
                ArtistName = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                PrimaryArtistName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                PrimaryArtistSortName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, collation: "NOCASE")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Songs", x => x.Id);
                table.ForeignKey(
                    name: "FK_Songs_Albums_AlbumId",
                    column: x => x.AlbumId,
                    principalTable: "Albums",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_Songs_Folders_FolderId",
                    column: x => x.FolderId,
                    principalTable: "Folders",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "SmartPlaylistRules",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                SmartPlaylistId = table.Column<Guid>(type: "TEXT", nullable: false),
                Field = table.Column<string>(type: "TEXT", nullable: false),
                Operator = table.Column<string>(type: "TEXT", nullable: false),
                TagName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                Value = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                SecondValue = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Order = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SmartPlaylistRules", x => x.Id);
                table.ForeignKey(
                    name: "FK_SmartPlaylistRules_SmartPlaylists_SmartPlaylistId",
                    column: x => x.SmartPlaylistId,
                    principalTable: "SmartPlaylists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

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

        migrationBuilder.CreateTable(
            name: "GenreSong",
            columns: table => new
            {
                GenresId = table.Column<Guid>(type: "TEXT", nullable: false),
                SongsId = table.Column<Guid>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GenreSong", x => new { x.GenresId, x.SongsId });
                table.ForeignKey(
                    name: "FK_GenreSong_Genres_GenresId",
                    column: x => x.GenresId,
                    principalTable: "Genres",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_GenreSong_Songs_SongsId",
                    column: x => x.SongsId,
                    principalTable: "Songs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ListenHistory",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                SongId = table.Column<Guid>(type: "TEXT", nullable: false),
                ListenTimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                IsEligibleForScrobbling = table.Column<bool>(type: "INTEGER", nullable: false),
                ListenDurationTicks = table.Column<long>(type: "INTEGER", nullable: false),
                EndReason = table.Column<string>(type: "TEXT", nullable: false),
                ContextType = table.Column<string>(type: "TEXT", nullable: false),
                ContextId = table.Column<Guid>(type: "TEXT", nullable: true),
                IsSubmittedToListenBrainz = table.Column<bool>(type: "INTEGER", nullable: false),
                IsSubmittedToServer = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ListenHistory", x => x.Id);
                table.ForeignKey(
                    name: "FK_ListenHistory_Songs_SongId",
                    column: x => x.SongId,
                    principalTable: "Songs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlaylistSongs",
            columns: table => new
            {
                PlaylistId = table.Column<Guid>(type: "TEXT", nullable: false),
                SongId = table.Column<Guid>(type: "TEXT", nullable: false),
                Order = table.Column<double>(type: "REAL", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlaylistSongs", x => new { x.PlaylistId, x.SongId });
                table.ForeignKey(
                    name: "FK_PlaylistSongs_Playlists_PlaylistId",
                    column: x => x.PlaylistId,
                    principalTable: "Playlists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlaylistSongs_Songs_SongId",
                    column: x => x.SongId,
                    principalTable: "Songs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SongArtists",
            columns: table => new
            {
                SongId = table.Column<Guid>(type: "TEXT", nullable: false),
                ArtistId = table.Column<Guid>(type: "TEXT", nullable: false),
                Order = table.Column<int>(type: "INTEGER", nullable: false),
                SortName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SongArtists", x => new { x.SongId, x.ArtistId });
                table.ForeignKey(
                    name: "FK_SongArtists_Artists_ArtistId",
                    column: x => x.ArtistId,
                    principalTable: "Artists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_SongArtists_Songs_SongId",
                    column: x => x.SongId,
                    principalTable: "Songs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AlbumArtists_ArtistId",
            table: "AlbumArtists",
            column: "ArtistId");

        migrationBuilder.CreateIndex(
            name: "IX_Albums_ArtistName",
            table: "Albums",
            column: "ArtistName");

        migrationBuilder.CreateIndex(
            name: "IX_Albums_PrimaryArtistName",
            table: "Albums",
            column: "PrimaryArtistName");

        migrationBuilder.CreateIndex(
            name: "IX_Albums_PrimaryArtistSortName",
            table: "Albums",
            column: "PrimaryArtistSortName");

        migrationBuilder.CreateIndex(
            name: "IX_Albums_SortTitle",
            table: "Albums",
            column: "SortTitle");

        migrationBuilder.CreateIndex(
            name: "IX_Albums_Title",
            table: "Albums",
            column: "Title");

        migrationBuilder.CreateIndex(
            name: "IX_Albums_Year",
            table: "Albums",
            column: "Year");

        migrationBuilder.CreateIndex(
            name: "IX_Artists_MetadataLastCheckedUtc_NullOnly",
            table: "Artists",
            column: "MetadataLastCheckedUtc",
            filter: "\"MetadataLastCheckedUtc\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Artists_Name",
            table: "Artists",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Artists_SortName",
            table: "Artists",
            column: "SortName");

        migrationBuilder.CreateIndex(
            name: "IX_Folders_ParentFolderId",
            table: "Folders",
            column: "ParentFolderId");

        migrationBuilder.CreateIndex(
            name: "IX_Folders_Path",
            table: "Folders",
            column: "Path",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Genres_Name",
            table: "Genres",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_GenreSong_SongsId",
            table: "GenreSong",
            column: "SongsId");

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_ContextStats",
            table: "ListenHistory",
            columns: new[] { "ContextType", "ContextId", "IsEligibleForScrobbling", "EndReason" });

        migrationBuilder.CreateIndex(
            name: "IX_ListenHistory_ListenTimestampUtc",
            table: "ListenHistory",
            column: "ListenTimestampUtc");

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

        migrationBuilder.CreateIndex(
            name: "IX_Playlists_Name",
            table: "Playlists",
            column: "Name",
            unique: true,
            filter: "\"ServerFolderId\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Playlists_ServerFolderId_RemoteId",
            table: "Playlists",
            columns: new[] { "ServerFolderId", "RemoteId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PlaylistSongs_PlaylistId_Order",
            table: "PlaylistSongs",
            columns: new[] { "PlaylistId", "Order" });

        migrationBuilder.CreateIndex(
            name: "IX_PlaylistSongs_SongId",
            table: "PlaylistSongs",
            column: "SongId");

        migrationBuilder.CreateIndex(
            name: "IX_SmartPlaylistRules_SmartPlaylistId_Order",
            table: "SmartPlaylistRules",
            columns: new[] { "SmartPlaylistId", "Order" });

        migrationBuilder.CreateIndex(
            name: "IX_SmartPlaylists_Name",
            table: "SmartPlaylists",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SongArtists_ArtistId",
            table: "SongArtists",
            column: "ArtistId");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_AlbumId_DiscNumber_TrackNumber",
            table: "Songs",
            columns: new[] { "AlbumId", "DiscNumber", "TrackNumber" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_Bpm_PrimaryArtistSortName",
            table: "Songs",
            columns: new[] { "Bpm", "PrimaryArtistSortName" });

        migrationBuilder.CreateIndex(
            name: "IX_Songs_DateAddedToLibrary",
            table: "Songs",
            column: "DateAddedToLibrary");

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
            name: "IX_Songs_FilePath",
            table: "Songs",
            column: "FilePath",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Songs_FolderId_DirectoryPath",
            table: "Songs",
            columns: new[] { "FolderId", "DirectoryPath" });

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
            name: "IX_Songs_PrimaryArtistName",
            table: "Songs",
            column: "PrimaryArtistName");

        migrationBuilder.CreateIndex(
            name: "IX_Songs_PrimaryArtistSortName",
            table: "Songs",
            column: "PrimaryArtistSortName");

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
            name: "IX_Songs_Year",
            table: "Songs",
            column: "Year");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AlbumArtists");

        migrationBuilder.DropTable(
            name: "EmbeddedLyrics");

        migrationBuilder.DropTable(
            name: "GenreSong");

        migrationBuilder.DropTable(
            name: "ListenHistory");

        migrationBuilder.DropTable(
            name: "MusicServers");

        migrationBuilder.DropTable(
            name: "PlaylistSongs");

        migrationBuilder.DropTable(
            name: "SmartPlaylistRules");

        migrationBuilder.DropTable(
            name: "SongArtists");

        migrationBuilder.DropTable(
            name: "Genres");

        migrationBuilder.DropTable(
            name: "Playlists");

        migrationBuilder.DropTable(
            name: "SmartPlaylists");

        migrationBuilder.DropTable(
            name: "Artists");

        migrationBuilder.DropTable(
            name: "Songs");

        migrationBuilder.DropTable(
            name: "Albums");

        migrationBuilder.DropTable(
            name: "Folders");
    }
}
