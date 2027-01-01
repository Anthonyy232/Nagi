using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Nagi.Core.Data;
using Nagi.Core.Model;
using SQLitePCL;

namespace Nagi.Core.Scanning;

internal static class SongBatchWriter
{
    public static void Insert(MusicDbContext context, IDbContextTransaction transaction, IReadOnlyList<Album>? albums,
        IReadOnlyList<Song> songs, CancellationToken cancellationToken)
    {
        var connection = ((SqliteConnection)transaction.GetDbTransaction().Connection!).Handle!;
        try
        {
            if (albums is { Count: > 0 })
            {
                using var albumCredits = new InsertStatement(connection, "AlbumArtists", "AlbumId", "ArtistId", "Order", "SortName");
                InsertRows(context.Model.FindEntityType(typeof(Album))!, albums, album => album.SyncDenormalizedFields(),
                    album => InsertCredits(albumCredits, album.Id, album.AlbumArtists));
            }

            using var songCredits = new InsertStatement(connection, "SongArtists", "SongId", "ArtistId", "Order", "SortName");
            using var genreInsert = new InsertStatement(connection, "GenreSong", "SongsId", "GenresId");
            using var lyricsInsert = new InsertStatement(connection, "EmbeddedLyrics", "SongId", "Text");
            InsertRows(context.Model.FindEntityType(typeof(Song))!, songs, song => song.SyncDenormalizedFields(), song =>
            {
                InsertCredits(songCredits, song.Id, song.SongArtists);
                foreach (var genre in song.Genres)
                {
                    genreInsert.Bind(1, song.Id);
                    genreInsert.Bind(2, genre.Id);
                    genreInsert.Execute();
                }
                if (song.EmbeddedLyrics is { } lyrics)
                {
                    lyricsInsert.Bind(1, song.Id);
                    lyricsInsert.Bind(2, lyrics.Text);
                    lyricsInsert.Execute();
                }
            });
        }
        catch (DbException ex)
        {
            throw new DbUpdateException("Failed to insert imported songs.", ex);
        }

        void InsertRows<T>(IEntityType mapping, IReadOnlyList<T> rows, Action<T> prepare, Action<T> insertLinks) where T : class
        {
            var columns = mapping.GetProperties().Where(p => p.GetBeforeSaveBehavior() == PropertySaveBehavior.Save).ToArray();
            var getters = columns.Select(column => column.GetGetter()).ToArray();
            using var insert = new InsertStatement(connection, mapping.GetTableName()!,
                columns.Select(column => column.GetColumnName()).ToArray());
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                prepare(row);
                for (var i = 0; i < getters.Length; i++)
                    insert.Bind(i + 1, getters[i].GetClrValue(row));
                insert.Execute();
                insertLinks(row);
            }
        }
    }

    private static void InsertCredits(InsertStatement insert, Guid id, IEnumerable<IArtistCredit> credits)
    {
        foreach (var credit in credits)
        {
            insert.Bind(1, id);
            insert.Bind(2, credit.Artist.Id);
            insert.Bind(3, credit.Order);
            insert.Bind(4, credit.SortName);
            insert.Execute();
        }
    }

    private sealed class InsertStatement : IDisposable
    {
        private readonly sqlite3_stmt _statement;
        private readonly sqlite3 _connection;

        public InsertStatement(sqlite3 connection, string table, params string[] names)
        {
            _connection = connection;
            var columns = string.Join(", ", names.Select(name => $"\"{name}\""));
            var placeholders = string.Join(", ", Enumerable.Repeat("?", names.Length));
            var sql = $"INSERT INTO \"{table}\" ({columns}) VALUES ({placeholders})";
            Check(raw.sqlite3_prepare_v2(connection, sql, out _statement));
        }

        public void Bind(int index, object? value)
        {
            Check(value switch
            {
                null => raw.sqlite3_bind_null(_statement, index),
                string text => BindText(index, text),
                bool flag => raw.sqlite3_bind_int(_statement, index, flag ? 1 : 0),
                int number => raw.sqlite3_bind_int(_statement, index, number),
                long number => raw.sqlite3_bind_int64(_statement, index, number),
                double number => raw.sqlite3_bind_double(_statement, index, number),
                Guid id => BindId(index, id),
                DateTime date => BindDate(index, date),
                _ => throw new InvalidOperationException($"Unsupported song value {value.GetType()}.")
            });
        }

        private int BindText(int index, string text)
        {
            Span<byte> utf8 = stackalloc byte[512];
            return Encoding.UTF8.TryGetBytes(text, utf8, out var written)
                ? raw.sqlite3_bind_text(_statement, index, utf8[..written])
                : raw.sqlite3_bind_text(_statement, index, Encoding.UTF8.GetBytes(text));
        }

        private int BindId(int index, Guid id)
        {
            Span<byte> text = stackalloc byte[36];
            id.TryFormat(text, out _);
            Ascii.ToUpperInPlace(text, out _);
            return raw.sqlite3_bind_text(_statement, index, text);
        }

        private int BindDate(int index, DateTime date)
        {
            Span<byte> text = stackalloc byte[27];
            date.TryFormat(text, out var written, "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
            return raw.sqlite3_bind_text(_statement, index, text[..written]);
        }

        public void Execute()
        {
            Check(raw.sqlite3_step(_statement));
            Check(raw.sqlite3_reset(_statement));
        }

        private void Check(int rc) => SqliteException.ThrowExceptionForRC(rc, _connection);

        public void Dispose() => _statement.Dispose();
    }
}
