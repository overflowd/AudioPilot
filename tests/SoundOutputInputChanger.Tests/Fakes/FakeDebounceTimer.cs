using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Tests.Fakes;

public sealed class FakeDebounceTimer : IDebounceTimer
{
    private Action? _pendingCallback;

    public bool HasPending => _pendingCallback is not null;
    public TimeSpan? LastDelay { get; private set; }
    public int ScheduleCount { get; private set; }
    public int CancelCount { get; private set; }
    public int FiredCount { get; private set; }

    public void Schedule(TimeSpan delay, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _pendingCallback = callback;
        LastDelay = delay;
        ScheduleCount++;
    }

    public void Cancel()
    {
        _pendingCallback = null;
        CancelCount++;
    }

    public void FirePending()
    {
        var callback = _pendingCallback;
        if (callback is null)
        {
            return;
        }

        _pendingCallback = null;
        FiredCount++;
        callback();
    }
}
