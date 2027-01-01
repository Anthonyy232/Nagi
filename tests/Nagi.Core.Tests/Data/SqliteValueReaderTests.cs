using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Nagi.Core.Data;
using Xunit;

namespace Nagi.Core.Tests.Data;

public class SqliteValueReaderTests
{
    [Theory]
    [InlineData("2024-02-29 23:59:59")]
    [InlineData("2024-02-29 23:59:59.1")]
    [InlineData("2024-02-29 23:59:59.0000001")]
    [InlineData("2024-02-29 23:59:59.9999999")]
    [InlineData("2024-02-29T23:59:59.123Z")]
    [InlineData("2024-02-29 23:59:59+02:00")]
    [InlineData(2451545.0)]
    public void ReadTimestamp_PreservesProviderTicksAndKind(object value)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT $date, $date";
        command.Parameters.AddWithValue("$date", value);
        using var reader = command.ExecuteReader();
        reader.Read().Should().BeTrue();

        var actual = reader.ReadTimestamp(0);
        var expected = reader.GetDateTime(1);

        actual.Ticks.Should().Be(expected.Ticks);
        actual.Kind.Should().Be(expected.Kind);
    }
}
