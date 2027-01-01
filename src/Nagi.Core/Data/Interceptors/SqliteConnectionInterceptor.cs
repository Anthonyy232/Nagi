using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Library;
using System.Data.Common;

namespace Nagi.Core.Data.Interceptors;

public sealed class SqliteConnectionInterceptor : DbConnectionInterceptor
{
    public static SqliteConnectionInterceptor Instance { get; } = new();

    private SqliteConnectionInterceptor() { }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ConfigureConnection(connection);
    }

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        ConfigureConnection(connection);
        return Task.CompletedTask;
    }

    internal static void RegisterPathKey(SqliteConnection connection) =>
        connection.CreateFunction("nagi_path_key", (string? path) => path is null ? null : PathCanonicalizer.LibraryKey(path),
            isDeterministic: true);

    private static void ConfigureConnection(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite) return;
        RegisterPathKey(sqlite);
        sqlite.CreateFunction<string, string>("nagi_sort_key", SortKeyHelper.Normalize, isDeterministic: true);
        sqlite.CreateFunction("lower", (string? value) => value?.ToLowerInvariant(), isDeterministic: true);
        sqlite.CreateFunction("nagi_search_key", (string? value) => value is null ? null : LibrarySearch.Fold(value),
            isDeterministic: true);
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "PRAGMA journal_mode=WAL; " +
            "PRAGMA synchronous=NORMAL; " +
            "PRAGMA cache_size=-32000; " +
            "PRAGMA temp_store=MEMORY; " +
            "PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
    }
}
