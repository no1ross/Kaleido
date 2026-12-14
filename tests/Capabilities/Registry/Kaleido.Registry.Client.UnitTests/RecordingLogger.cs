using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.Client.UnitTests;

internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message, bool HasTemplate)> records = new();

    public (LogLevel Level, string Message, bool HasTemplate)[] Records => [.. records];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel level) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var fields = state as IEnumerable<KeyValuePair<string, object?>>;
        records.Enqueue((logLevel, formatter(state, exception), fields?.Any(field => field.Key == "{OriginalFormat}") == true));
    }
}
