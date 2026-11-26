using System.IO;
using Microsoft.Extensions.Logging;

namespace TimeTracker.App.Hosting;

/// <summary>Daily rolling log files in <c>&lt;data&gt;\logs\timetracker-yyyyMMdd.log</c>, keeping
/// the newest <see cref="KeepDays"/> files. Small on purpose: no third-party logging package.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const int KeepDays = 14;
    private readonly string _dir;
    private readonly object _gate = new();

    public FileLoggerProvider(string dataFolder)
    {
        _dir = Path.Combine(dataFolder, "logs");
        Directory.CreateDirectory(_dir);
        Prune();
    }

    public string CurrentFile => Path.Combine(_dir, $"timetracker-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);
    public void Dispose() { }

    internal void Write(string line)
    {
        // Logging must never be what takes the app down.
        try { lock (_gate) File.AppendAllText(CurrentFile, line); } catch { }
    }

    private void Prune()
    {
        try
        {
            foreach (var old in Directory.GetFiles(_dir, "timetracker-*.log").OrderByDescending(f => f).Skip(KeepDays))
                File.Delete(old);
        }
        catch { }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var name = category[(category.LastIndexOf('.') + 1)..];
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {logLevel.ToString()[..4].ToUpperInvariant()} {name}: {formatter(state, exception)}";
            if (exception is not null) line += Environment.NewLine + exception;
            owner.Write(line + Environment.NewLine);
        }
    }
}
