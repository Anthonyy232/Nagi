using Serilog.Core;
using Serilog.Events;

namespace Nagi.Presentation.Logging;

internal sealed class MemoryLog : ILogEventSink
{
    private const int MaxEntries = 200;

    private readonly Lock _gate = new();
    private readonly Queue<string> _events = new(MaxEntries);

    private MemoryLog()
    {
    }

    public static MemoryLog Instance { get; } = new();

    public void Emit(LogEvent logEvent)
    {
        lock (_gate)
        {
            if (_events.Count == MaxEntries) _events.Dequeue();
            _events.Enqueue(logEvent.MessageTemplate.Text);
        }
    }

    public string GetContent()
    {
        lock (_gate) return string.Join(Environment.NewLine, _events);
    }
}
