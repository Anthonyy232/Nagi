using AwesomeAssertions;
using Nagi.Presentation.Logging;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace Nagi.Presentation.Tests.Logging;

public class MemoryLogTests
{
    [Fact]
    public void CrashReport_KeepsOperationsAndFailureLocationsWithoutPersonalDetails()
    {
        var cause = new IOException(@"C:\Users\private-user\Music\track.flac");
        void Fail() => throw new InvalidOperationException("private-error", cause);
        var crash = Record.Exception(Fail)!;
        MemoryLog.Instance.Emit(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning,
            new IOException("private-server"), new MessageTemplateParser().Parse("Playing {Title} from /stream?ApiKey=private-token"),
            [new LogEventProperty("Title", new ScalarValue("private-song"))]));

        var report = AppLogging.BuildCrashReport(crash);

        report.Should().Contain("Playing").And.Contain(nameof(InvalidOperationException))
            .And.Contain(nameof(IOException)).And.Contain(nameof(MemoryLogTests))
            .And.NotContain("private-").And.NotContain("MemoryLogTests.cs");
    }

    [Fact]
    public void LocalLog_HidesCredentialsInBothMessageValuesAndExceptions()
    {
        var error = new IOException("https://music.example.com/stream?static=true&ApiKey=private-token");
        var entry = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, error,
            new MessageTemplateParser().Parse("Fetching {Url}"),
            [new LogEventProperty("Url", new ScalarValue("https://www.theaudiodb.com/api/v1/json/private-key/artist-mb.php"))]);
        using var output = new StringWriter();

        new LocalLogFormatter().Format(entry, output);

        output.ToString().Should().Contain("artist-mb.php").And.Contain("music.example.com/stream")
            .And.NotContain("private-");
    }

    [Fact]
    public void ConcurrentLogging_RemainsBounded_AndRetainsLatestEventsInOrder()
    {
        var sink = MemoryLog.Instance;
        var parser = new MessageTemplateParser();
        var message = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            parser.Parse("Concurrent entry"), []);

        Parallel.For(0, 10000, _ => sink.Emit(message));

        sink.GetContent().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Should().HaveCount(200);

        for (var i = 0; i <= 200; i++)
            sink.Emit(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
                parser.Parse($"Entry {i}"), []));

        sink.GetContent().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Should().Equal(Enumerable.Range(1, 200).Select(i => $"Entry {i}"));
    }
}
