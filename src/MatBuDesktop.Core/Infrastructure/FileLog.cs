using System.Text;

namespace MatBuDesktop.Core.Infrastructure;

/// <summary>One log file per day in the data folder, kept for two weeks. Never tokens, never the content of files.</summary>
public sealed class FileLog(string folder) : ILoggerProvider
{
    private const int KeptDays = 14;
    private readonly Lock _gate = new();
    private DateOnly _cleaned;

    public ILogger CreateLogger(string category) => new Writer(this, category.Split('.')[^1]);
    public void Dispose() { }

    private void Write(LogLevel level, string category, string message, Exception? exception)
    {
        try
        {
            lock (_gate)
            {
                var now = DateTime.Now;
                Directory.CreateDirectory(folder);
                Clean(DateOnly.FromDateTime(now));
                File.AppendAllText(Path.Combine(folder, $"matbu-{now:yyyyMMdd}.log"), $"{now:HH:mm:ss.fff} {level.ToString()[..4].ToUpperInvariant()} {category}: {message}{(exception is null ? "" : Environment.NewLine + exception)}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        // A log that cannot be written must not end a backup.
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { }
    }

    private void Clean(DateOnly today)
    {
        if (_cleaned == today) return;
        _cleaned = today;
        foreach (var file in Directory.EnumerateFiles(folder, "matbu-*.log"))
            if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-KeptDays)) File.Delete(file);
    }

    private sealed class Writer(FileLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            if (IsEnabled(level)) log.Write(level, category, format(state, exception), exception);
        }
    }
}
