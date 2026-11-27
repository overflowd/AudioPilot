using System.ComponentModel;
using System.Diagnostics;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Audio.Services;

public sealed class LightweightProcessMonitor : IProcessMonitor, IDisposable
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(1200);

    private readonly TimeSpan _pollInterval;
    private readonly Lock _sync = new();

    private HashSet<string> _lastSnapshot = new(StringComparer.Ordinal);
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public LightweightProcessMonitor(TimeSpan? pollInterval = null)
    {
        TimeSpan resolved = pollInterval ?? DefaultPollInterval;
        if (resolved <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), resolved, "Poll interval must be positive.");
        }

        _pollInterval = resolved;
    }

    public event EventHandler<IReadOnlySet<string>>? RunningExesChanged;

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_cts is not null)
            {
                return;
            }

            _lastSnapshot = CaptureRunningExes();

            var cts = new CancellationTokenSource();
            _cts = cts;
            CancellationToken token = cts.Token;

            _ = Task.Run(() => PollLoopAsync(cts, token));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? ctsToCancel;
        lock (_sync)
        {
            ctsToCancel = _cts;
            _cts = null;
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Poll loop already completed and disposed the token source.
            }
        }
    }

    public IReadOnlySet<string> GetRunningExes()
    {
        return CaptureRunningExes();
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

    private async Task PollLoopAsync(CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(_pollInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                HashSet<string> current = CaptureRunningExes();
                HashSet<string>? changed = null;

                lock (_sync)
                {
                    if (token.IsCancellationRequested || _disposed)
                    {
                        break;
                    }

                    if (!_lastSnapshot.SetEquals(current))
                    {
                        _lastSnapshot = current;
                        changed = current;
                    }
                }

                if (changed is not null)
                {
                    try
                    {
                        RunningExesChanged?.Invoke(this, changed);
                    }
                    catch
                    {
                        // Keep polling loop resilient to subscriber exceptions.
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            cts.Dispose();
        }
    }

    public static string NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return string.Empty;
        }

        string trimmed = processName.Trim();
        if (!trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed += ".exe";
        }

        return ExeNameNormalizer.Normalize(trimmed);
    }

    private static HashSet<string> CaptureRunningExes()
    {
        var exes = new HashSet<string>(StringComparer.Ordinal);
        Process[] processes;

        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return exes;
        }

        foreach (Process process in processes)
        {
            using (process)
            {
                try
                {
                    if (process.Id <= 4)
                    {
                        continue;
                    }

                    string normalized = NormalizeProcessName(process.ProcessName);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        exes.Add(normalized);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Process exited during enumeration.
                }
                catch (Win32Exception)
                {
                    // Protected process denied access.
                }
            }
        }

        return exes;
    }
}
