namespace SanSoft.VPNReconnect;

public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(long Id, DateTime Time, LogLevel Level, string Message);

/// <summary>
/// Protokoll im Arbeitsspeicher (nicht persistent), begrenzt auf die letzten Einträge.
/// Ereignisse werden im UI-Thread ausgelöst.
/// </summary>
public sealed class LogBuffer
{
    public const int MaxEntries = 1000;

    private readonly object _lock = new();
    private readonly Queue<LogEntry> _entries = new();
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private long _nextId;

    public event Action<LogEntry>? EntryAdded;
    public event Action? Cleared;

    public void Info(string message) => Add(LogLevel.Info, message);
    public void Warn(string message) => Add(LogLevel.Warning, message);
    public void Error(string message) => Add(LogLevel.Error, message);

    public void Add(LogLevel level, string message)
    {
        LogEntry entry;
        lock (_lock)
        {
            entry = new LogEntry(++_nextId, DateTime.Now, level, message);
            _entries.Enqueue(entry);
            while (_entries.Count > MaxEntries) _entries.Dequeue();
        }
        System.Diagnostics.Debug.WriteLine($"{entry.Time:HH:mm:ss} [{level}] {message}");
        Raise(() => EntryAdded?.Invoke(entry));
    }

    public LogEntry[] Snapshot()
    {
        lock (_lock) return _entries.ToArray();
    }

    public void Clear()
    {
        lock (_lock) _entries.Clear();
        Raise(() => Cleared?.Invoke());
    }

    private void Raise(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }
}
