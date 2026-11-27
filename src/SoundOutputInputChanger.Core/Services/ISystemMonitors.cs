namespace SoundOutputInputChanger.Core.Services;

public interface IDebounceTimer
{
    void Schedule(TimeSpan delay, Action callback);
    void Cancel();
}

public interface IForegroundWindowMonitor
{
    event EventHandler<string?>? ForegroundExeChanged;
    void Start();
    void Stop();
    string? GetCurrentForegroundExe();
}

public interface IProcessMonitor
{
    event EventHandler<IReadOnlySet<string>>? RunningExesChanged;
    void Start();
    void Stop();
    IReadOnlySet<string> GetRunningExes();
}
