using System;
using System.Collections.Generic;
using System.Linq;

namespace Mahakala.Core;

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record IdeNotification(
    Guid Id,
    NotificationSeverity Severity,
    string Title,
    string Message,
    string Source,
    DateTimeOffset Timestamp,
    string? ActionLabel = null,
    Action? Action = null,
    bool IsRead = false);

public sealed class NotificationService
{
    private const int MaxHistory = 100;
    private readonly List<IdeNotification> _history = [];
    private readonly object _sync = new();

    public event EventHandler<IdeNotification>? NotificationAdded;
    public event EventHandler? HistoryChanged;

    public IReadOnlyList<IdeNotification> History
    {
        get { lock (_sync) return _history.ToArray(); }
    }

    public int UnreadCount
    {
        get { lock (_sync) return _history.Count(n => !n.IsRead); }
    }

    public IdeNotification Notify(
        NotificationSeverity severity,
        string title,
        string message,
        string source = "IDE",
        string? actionLabel = null,
        Action? action = null)
    {
        var item = new IdeNotification(
            Guid.NewGuid(),
            severity,
            title,
            message,
            source,
            DateTimeOffset.Now,
            actionLabel,
            action,
            IsRead: false);

        lock (_sync)
        {
            _history.Insert(0, item);
            if (_history.Count > MaxHistory)
                _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
        }

        NotificationAdded?.Invoke(this, item);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public void MarkAllRead()
    {
        lock (_sync)
        {
            for (var i = 0; i < _history.Count; i++)
            {
                if (!_history[i].IsRead)
                    _history[i] = _history[i] with { IsRead = true };
            }
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearHistory()
    {
        lock (_sync)
            _history.Clear();
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }
}
