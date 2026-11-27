using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.App.Services;

public sealed class WpfDebounceTimer : IDebounceTimer, IDisposable
{
    private readonly Lock _sync = new();
    private System.Threading.Timer? _timer;
    private Action? _pendingCallback;
    private long _generation;
    private bool _disposed;

    public void Schedule(TimeSpan delay, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var dueTime = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        System.Threading.Timer? previousTimer;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var expectedGeneration = ++_generation;
            previousTimer = _timer;
            _pendingCallback = callback;
            _timer = new System.Threading.Timer(
                OnTimerElapsed,
                expectedGeneration,
                dueTime,
                Timeout.InfiniteTimeSpan);
        }

        previousTimer?.Dispose();
    }

    public void Cancel()
    {
        System.Threading.Timer? timerToDispose;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _generation++;
            _pendingCallback = null;
            timerToDispose = _timer;
            _timer = null;
        }

        timerToDispose?.Dispose();
    }

    public void Dispose()
    {
        System.Threading.Timer? timerToDispose;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            _pendingCallback = null;
            timerToDispose = _timer;
            _timer = null;
        }

        timerToDispose?.Dispose();
    }

    private void OnTimerElapsed(object? state)
    {
        if (state is not long expectedGeneration)
        {
            return;
        }

        Action? callbackToRun;
        System.Threading.Timer? timerToDispose;

        lock (_sync)
        {
            if (_disposed || _generation != expectedGeneration || _pendingCallback is null)
            {
                return;
            }

            callbackToRun = _pendingCallback;
            _pendingCallback = null;
            timerToDispose = _timer;
            _timer = null;
        }

        timerToDispose?.Dispose();
        callbackToRun();
    }
}
