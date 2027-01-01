using System.Diagnostics;
using System.Globalization;
using System.Text;
using Nagi.Core.Platform;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace Nagi.Presentation.Logging;

public static class AppLogging
{
    public static void Configure(string logsDirectory)
    {
        var logFilePath = Path.Combine(logsDirectory, "log.txt");
        var formatter = new LocalLogFormatter();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Migrations", LogEventLevel.Error)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Error)
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithThreadId()
            .WriteTo.Debug(formatter)
            .WriteTo.File(formatter, logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true)
            .WriteTo.Sink(MemoryLog.Instance)
            .CreateLogger();
    }

    public static string BuildCrashReport(Exception exception)
    {
        var report = new StringBuilder(MemoryLog.Instance.GetContent());
        report.AppendLine().AppendLine("--- EXCEPTION DETAILS ---");
        for (var error = exception; error != null; error = error.InnerException)
        {
            report.AppendLine($"{error.GetType().FullName} (0x{error.HResult:X8})");
            report.AppendLine(new StackTrace(error, false).ToString());
        }

        return UrlRedaction.RemoveCredentials(report.ToString());
    }
}

internal sealed class LocalLogFormatter : ITextFormatter
{
    private readonly MessageTemplateTextFormatter _formatter = new(
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{ThreadId}] {Message:lj}{NewLine}{Exception}");

    public void Format(LogEvent logEvent, TextWriter output)
    {
        using var buffer = new StringWriter(CultureInfo.InvariantCulture);
        _formatter.Format(logEvent, buffer);
        output.Write(UrlRedaction.RemoveCredentials(buffer.ToString()));
    }
}
