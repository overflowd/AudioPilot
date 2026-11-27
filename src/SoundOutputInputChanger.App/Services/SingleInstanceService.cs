using System.IO;
using System.IO.Pipes;
using System.Text;

namespace SoundOutputInputChanger.App.Services;

public sealed class SingleInstanceService : IDisposable
{
    public const string DefaultMutexName = @"Local\SoundOutputInputChanger_SingleInstance";
    public const string DefaultPipeName = "SoundOutputInputChanger_Activate";

    private readonly string _mutexName;
    private readonly string _pipeName;
    private readonly Lock _sync = new();

    private Mutex? _mutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _listenerCts;
    private bool _disposed;

    public SingleInstanceService(string? mutexName = null, string? pipeName = null)
    {
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName;
    }

    public bool TryAcquirePrimary()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_ownsMutex && _mutex is not null)
            {
                return true;
            }

            var candidate = new Mutex(initiallyOwned: true, name: _mutexName, createdNew: out var createdNew);
            if (!createdNew)
            {
                candidate.Dispose();
                return false;
            }

            _mutex = candidate;
            _ownsMutex = true;
            return true;
        }
    }

    public void SignalPrimaryToActivate()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeout: 1500);
            var payload = Encoding.UTF8.GetBytes("ACTIVATE\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();
        }
        catch (TimeoutException)
        {
            // Primary instance did not respond within the timeout window.
        }
        catch (IOException)
        {
            // Primary instance pipe closed before signal completed.
        }
        catch (ObjectDisposedException)
        {
            // Pipe stream already disposed.
        }
    }

    public void StartActivationListener(Action onActivate)
    {
        ArgumentNullException.ThrowIfNull(onActivate);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_listenerCts is not null)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _listenerCts = cts;
            var token = cts.Token;

            _ = Task.Run(() => ListenLoopAsync(onActivate, cts, token));
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToCancel;
        Mutex? mutexToDispose;
        bool releaseMutex;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ctsToCancel = _listenerCts;
            _listenerCts = null;
            mutexToDispose = _mutex;
            _mutex = null;
            releaseMutex = _ownsMutex;
            _ownsMutex = false;
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Listener loop already exited and disposed the token source.
            }
        }

        if (mutexToDispose is not null)
        {
            if (releaseMutex)
            {
                try
                {
                    mutexToDispose.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Disposed on a thread other than the acquiring thread.
                }
                catch (ObjectDisposedException)
                {
                    // Mutex already disposed.
                }
            }

            mutexToDispose.Dispose();
        }
    }

    private async Task ListenLoopAsync(Action onActivate, CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                try
                {
                    var buffer = new byte[64];
                    _ = await server.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // Client disconnected immediately after signaling; still activate window.
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    onActivate();
                }
                catch
                {
                    // Keep activation listener resilient to callback errors.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // Pipe server error during shutdown.
        }
        finally
        {
            cts.Dispose();
        }
    }
}
