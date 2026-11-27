using SoundOutputInputChanger.Core.Models;

namespace SoundOutputInputChanger.Core.Services;

public interface IActivityLog
{
    IReadOnlyList<ActivityLogEntry> Entries { get; }
    event EventHandler<ActivityLogEntry>? EntryAdded;
    void Info(string message);
    void Warn(string message);
    void Clear();
}

public sealed class InMemoryActivityLog : IActivityLog
{
    private readonly int _maxEntries;
    private readonly Lock _sync = new();
    private readonly Queue<ActivityLogEntry> _entries;

    public InMemoryActivityLog(int maxEntries = 200)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        _maxEntries = maxEntries;
        _entries = new Queue<ActivityLogEntry>(Math.Min(maxEntries, 64));
    }

    public IReadOnlyList<ActivityLogEntry> Entries
    {
        get
        {
            lock (_sync)
            {
                return _entries.ToArray();
            }
        }
    }

    public event EventHandler<ActivityLogEntry>? EntryAdded;

    public void Info(string message) => AddEntry(ActivityLogLevel.Info, message);

    public void Warn(string message) => AddEntry(ActivityLogLevel.Warning, message);

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    private void AddEntry(ActivityLogLevel level, string message)
    {
        var entry = new ActivityLogEntry(DateTimeOffset.Now, level, message ?? string.Empty);

        lock (_sync)
        {
            while (_entries.Count >= _maxEntries)
            {
                _entries.Dequeue();
            }

            _entries.Enqueue(entry);
        }

        EntryAdded?.Invoke(this, entry);
    }
}
