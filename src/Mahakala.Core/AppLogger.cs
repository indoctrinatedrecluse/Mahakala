using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Mahakala.Contracts;

namespace Mahakala.Core;

public enum LogLevel
{
    Info,
    Warning,
    Error
}

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Source, string Message)
{
    public string Formatted => $"[{Timestamp:HH:mm:ss}] [{Level.ToString().ToUpperInvariant()}] [{Source}] {Message}";
}

public interface IAppLogger : IExtensionLogger
{
    event EventHandler<LogEntry>? EntryAdded;
    string LogFilePath { get; }
    IReadOnlyList<LogEntry> GetRecentEntries();
    void Log(LogLevel level, string source, string message);
}

public sealed class AppLogger : IAppLogger, IDisposable
{
    private const int MaxInMemoryEntries = 1000;
    private readonly Lock _sync = new();
    private readonly List<LogEntry> _entries = [];
    private readonly StreamWriter? _writer;

    public AppLogger(string? logDirectory = null)
    {
        var dir = logDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Mahakala",
            "logs");
        LogFilePath = Path.Combine(dir, $"mahakala-{DateTime.Now:yyyyMMdd}.log");
        try
        {
            Directory.CreateDirectory(dir);
            var stream = new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream) { AutoFlush = true };
        }
        catch
        {
            // Logging must never crash the host if disk is read-only or locked.
        }
    }

    public event EventHandler<LogEntry>? EntryAdded;

    public string LogFilePath { get; }

    public IReadOnlyList<LogEntry> GetRecentEntries()
    {
        lock (_sync)
        {
            return _entries.ToArray();
        }
    }

    public void Log(LogLevel level, string source, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, source, message);
        lock (_sync)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxInMemoryEntries)
                _entries.RemoveAt(0);
            try
            {
                _writer?.WriteLine(entry.Formatted);
            }
            catch
            {
                // Ignore disk write failures.
            }
        }
        EntryAdded?.Invoke(this, entry);
    }

    public void Info(string message) => Log(LogLevel.Info, "Extension", message);
    public void Warning(string message) => Log(LogLevel.Warning, "Extension", message);
    public void Error(string message) => Log(LogLevel.Error, "Extension", message);

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
        }
    }
}
