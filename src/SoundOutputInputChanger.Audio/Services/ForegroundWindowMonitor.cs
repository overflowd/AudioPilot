using System.Runtime.InteropServices;
using SoundOutputInputChanger.Audio.Interop;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Audio.Services;

public sealed class ForegroundWindowMonitor : IForegroundWindowMonitor, IDisposable
{
    private readonly ProcessMetadataResolver _resolver;
    private readonly Lock _sync = new();
    private readonly Win32Native.WinEventDelegate _winEventCallback;

    private GCHandle _callbackPin;
    private IntPtr _hookHandle;
    private int _isStarted;
    private bool _disposed;

    public ForegroundWindowMonitor(ProcessMetadataResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _winEventCallback = OnWinEvent;
    }

    public event EventHandler<string?>? ForegroundExeChanged;

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_hookHandle != IntPtr.Zero)
            {
                return;
            }

            _callbackPin = GCHandle.Alloc(_winEventCallback);
            IntPtr handle = Win32Native.SetWinEventHook(
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                Win32Native.WINEVENT_OUTOFCONTEXT | Win32Native.WINEVENT_SKIPOWNPROCESS);

            if (handle == IntPtr.Zero)
            {
                if (_callbackPin.IsAllocated)
                {
                    _callbackPin.Free();
                }

                return;
            }

            _hookHandle = handle;
            Volatile.Write(ref _isStarted, 1);
        }
    }

    public void Stop()
    {
        IntPtr handleToUnhook;
        GCHandle pinToFree;

        lock (_sync)
        {
            Volatile.Write(ref _isStarted, 0);
            handleToUnhook = _hookHandle;
            _hookHandle = IntPtr.Zero;
            pinToFree = _callbackPin;
            _callbackPin = default;
        }

        if (handleToUnhook != IntPtr.Zero)
        {
            _ = Win32Native.UnhookWinEvent(handleToUnhook);
        }

        if (pinToFree.IsAllocated)
        {
            pinToFree.Free();
        }
    }

    public string? GetCurrentForegroundExe()
    {
        IntPtr hwnd = Win32Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        return _resolver.ResolveFromWindowHandle(hwnd)?.ExeName;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Stop();
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (Volatile.Read(ref _isStarted) == 0 ||
            eventType != Win32Native.EVENT_SYSTEM_FOREGROUND ||
            hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            string? exeName = _resolver.ResolveFromWindowHandle(hwnd)?.ExeName;
            ForegroundExeChanged?.Invoke(this, exeName);
        }
        catch
        {
            // Never allow managed exceptions to cross back across the Win32 hook boundary.
        }
    }
}
