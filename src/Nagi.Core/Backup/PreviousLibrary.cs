using System.Buffers;
using Microsoft.Data.Sqlite;
using Nagi.Core.Platform;
using Nagi.Core.Playlists;

namespace Nagi.Core.Backup;

public sealed class PreviousLibrary
{
    private static readonly SearchValues<char> InvalidPathCharacters = SearchValues.Create("<>:\"|?*");
    private readonly string _database;

    private PreviousLibrary(string database) => _database = database;

    public static PreviousLibrary? Find(IPathConfiguration paths)
    {
        if (Path.GetFileName(paths.AppDataRoot) != PathConfiguration.ProfileName) return null;
        var database = Path.Combine(Path.GetDirectoryName(paths.AppDataRoot)!, "nagi.db");
        return File.Exists(database) ? new PreviousLibrary(database) : null;
    }

    public Task<string> ExportAsync(string destination) => Task.Run(() =>
    {
        if (PathCanonicalizer.IsSameOrInside(Path.GetFullPath(destination), Path.GetDirectoryName(_database)))
            throw new IOException("Choose a folder outside Nagi's app data.");

        var staging = Directory.CreateTempSubdirectory("Nagi-Recovery-");
        try
        {
            var snapshot = Path.Combine(staging.FullName, "nagi.db");
            CopySnapshot(snapshot);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = snapshot,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            connection.Open();
            connection.CreateFunction<string, bool>("local_path", path =>
                PathCanonicalizer.IsWindowsPath(path) && !PathCanonicalizer.IsUncPath(path) &&
                !path.AsSpan(2).ContainsAny(InvalidPathCharacters) &&
                !path.AsSpan().ContainsAnyInRange('\0', '\u001f'));

            var output = Directory.CreateDirectory(Path.Combine(destination, $"Nagi 2.9 - {Guid.NewGuid():N}"));
            try
            {
                ExportFiles(connection, output.FullName);
                return output.FullName;
            }
            catch
            {
                output.Delete(true);
                throw;
            }
        }
        finally
        {
            staging.Delete(true);
        }
    });

    private void CopySnapshot(string snapshot)
    {
        // Even a read-only SQLite connection can create WAL sidecars. Deny writers while copying both files.
        using var source = File.OpenRead(_database);
        using var copy = File.Create(snapshot);
        source.CopyTo(copy);
        try
        {
            File.Copy(_database + "-wal", snapshot + "-wal");
        }
        catch (FileNotFoundException)
        {
            // SQLite removes the WAL after a clean shutdown.
        }
    }

    private static void ExportFiles(SqliteConnection connection, string directory)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA trusted_schema = OFF;
            CREATE TEMP VIEW LocalSongs AS
            SELECT Id, FilePath, IsLoved, PlayCount, SkipCount FROM Songs
            WHERE RemoteId IS NULL AND local_path(FilePath);
            """;
        command.ExecuteNonQuery();

        WriteLines("Folders.txt", "SELECT Path FROM Folders WHERE ParentFolderId IS NULL AND local_path(Path) ORDER BY Path");
        WriteLines("Play counts.jsonl", """
            SELECT json_object('file', FilePath, 'plays', PlayCount, 'skips', SkipCount)
            FROM LocalSongs WHERE PlayCount > 0 OR SkipCount > 0
            """);
        WriteLines("Listening history.jsonl", """
            SELECT json_object('file', s.FilePath, 'playedAtUtc', h.ListenTimestampUtc, 'durationTicks', h.ListenDurationTicks)
            FROM ListenHistory h JOIN LocalSongs s ON s.Id = h.SongId
            """);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        WritePlaylist("Favorites", "SELECT FilePath FROM LocalSongs WHERE IsLoved ORDER BY FilePath");
        using var playlists = connection.CreateCommand();
        playlists.CommandText = "SELECT Id, Name FROM Playlists WHERE ServerFolderId IS NULL ORDER BY Name";
        using var reader = playlists.ExecuteReader();
        while (reader.Read())
        {
            command.Parameters.AddWithValue("$id", reader.GetString(0));
            WritePlaylist(reader.GetString(1), """
                SELECT s.FilePath FROM PlaylistSongs ps JOIN LocalSongs s ON s.Id = ps.SongId
                WHERE ps.PlaylistId = $id ORDER BY ps."Order", ps.SongId
                """);
            command.Parameters.Clear();
        }

        void WriteLines(string name, string sql)
        {
            command.CommandText = sql;
            using var rows = command.ExecuteReader();
            using var writer = new StreamWriter(Path.Combine(directory, name));
            while (rows.Read()) writer.WriteLine(rows.GetString(0));
        }

        void WritePlaylist(string name, string sql)
        {
            command.CommandText = sql;
            using var rows = command.ExecuteReader();
            if (!rows.HasRows) return;
            var path = M3uPlaylistExportService.GetUniqueBatchExportPath(directory, name, names);
            using var writer = new StreamWriter(path);
            writer.WriteLine("#EXTM3U");
            while (rows.Read()) writer.WriteLine(rows.GetString(0));
        }
    }
}
