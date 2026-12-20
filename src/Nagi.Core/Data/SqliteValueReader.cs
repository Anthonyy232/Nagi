using System.Buffers.Text;
using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Nagi.Core.Data;

internal static class SqliteValueReader
{
    public static Guid ReadGuid(this SqliteDataReader reader, int ordinal) =>
        Guid.TryParse(raw.sqlite3_column_blob(reader.Handle!, ordinal), out var id) ? id : reader.GetGuid(ordinal);

    public static ReadOnlySpan<char> ReadText(this SqliteDataReader reader, int ordinal, Span<char> buffer)
    {
        var bytes = raw.sqlite3_column_blob(reader.Handle!, ordinal);
        return bytes.Length <= buffer.Length
            ? buffer[..Encoding.UTF8.GetChars(bytes, buffer)]
            : reader.GetString(ordinal);
    }

    public static DateTime ReadTimestamp(this SqliteDataReader reader, int ordinal)
    {
        var bytes = raw.sqlite3_column_blob(reader.Handle!, ordinal);
        if (bytes.Length is < 19 or 20 or > 27 || bytes[10] != ' ' || bytes.Length > 19 && bytes[19] != '.')
            return reader.GetDateTime(ordinal);

        Span<byte> roundTrip = stackalloc byte[27];
        ".0000000"u8.CopyTo(roundTrip[19..]);
        bytes.CopyTo(roundTrip);
        roundTrip[10] = (byte)'T';
        return Utf8Parser.TryParse(roundTrip, out DateTime timestamp, out _, 'O')
            ? timestamp
            : reader.GetDateTime(ordinal);
    }
}
