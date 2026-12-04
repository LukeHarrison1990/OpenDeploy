using System.Globalization;

namespace OpenDeploy.Server;

/// <summary>Writes the server's log to Logs\server-yyyyMMdd.log in the data folder, keeping 30 days.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly Lock _lock = new();

    public FileLoggerProvider(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        foreach (var old in Directory.EnumerateFiles(directory, "server-*.log").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)))
        {
            File.Delete(old);
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(LogLevel level, string category, string message, Exception? ex)
    {
        var now = DateTime.Now;
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{now:yyyy-MM-dd HH:mm:ss} {level.ToString().ToUpperInvariant()[..4]} {category.Split('.')[^1]}: {message}{(ex is null ? string.Empty : Environment.NewLine + ex)}{Environment.NewLine}");
        lock (_lock)
        {
            try
            {
                File.AppendAllText(Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"server-{now:yyyyMMdd}.log")), line);
            }
            catch (IOException)
            {
                // Never let logging take the server down.
            }
        }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= (category.StartsWith("Microsoft", StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Information);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                owner.Write(logLevel, category, formatter(state, exception), exception);
            }
        }
    }
}
