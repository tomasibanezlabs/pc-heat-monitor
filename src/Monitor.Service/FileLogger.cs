namespace PcHeatMonitor.Service;

/// <summary>
/// Minimal rotating file log for the service: logs\service.log (1 MB, 3 old files kept). Warnings and above
/// always; information only for start-up and configuration. No sensor values, no process names.
/// </summary>
public sealed class FileLoggerProvider(string folder) : ILoggerProvider
{
    private readonly object _gate = new();
    private const long MaxBytes = 1024 * 1024;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Write(LogLevel level, string category, string message, Exception? ex)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "service.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    for (var i = 2; i >= 1; i--)
                        if (File.Exists($"{path}.{i}")) File.Move($"{path}.{i}", $"{path}.{i + 1}", overwrite: true);
                    File.Move(path, $"{path}.1", overwrite: true);
                }
                var shortCategory = category[(category.LastIndexOf('.') + 1)..];
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {level,-11} {shortCategory}: {message}{(ex is null ? "" : Environment.NewLine + ex)}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() { }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information && !category.StartsWith("Microsoft.Hosting", StringComparison.Ordinal);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) owner.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
