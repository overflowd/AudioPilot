using System.IO;
using System.Runtime.ExceptionServices;
using SoundOutputInputChanger.Audio.Services;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;
using Xunit.Abstractions;

namespace SoundOutputInputChanger.Tests.Audio;

public class ProcessMetadataResolverTests
{
    private readonly ITestOutputHelper _output;

    public ProcessMetadataResolverTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ResolveFromProcessId_ForCurrentProcess_ReturnsNormalizedExeAndPath()
    {
        var resolver = new ProcessMetadataResolver();

        ProcessMetadata? metadata = resolver.ResolveFromProcessId(Environment.ProcessId);

        Assert.NotNull(metadata);
        Assert.Equal(Environment.ProcessId, metadata.ProcessId);
        Assert.False(string.IsNullOrWhiteSpace(metadata.ExeName));
        Assert.Equal(metadata.ExeName.ToLowerInvariant(), metadata.ExeName);
        Assert.EndsWith(".exe", metadata.ExeName, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(metadata.FullPath));
        Assert.True(File.Exists(metadata.FullPath), $"Expected process path to exist: {metadata.FullPath}");
        Assert.False(string.IsNullOrWhiteSpace(metadata.DisplayName));
        _output.WriteLine($"Resolved current process: PID={metadata.ProcessId}, Exe={metadata.ExeName}, Display={metadata.DisplayName}, Path={metadata.FullPath}");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public void ResolveFromProcessId_ForInvalidOrSystemPid_ReturnsNullWithoutThrowing(int pid)
    {
        var resolver = new ProcessMetadataResolver();

        ProcessMetadata? metadata = resolver.ResolveFromProcessId(pid);

        Assert.Null(metadata);
    }

    [Fact]
    public void ResolveFromWindowHandle_ZeroHandle_ReturnsNullWithoutThrowing()
    {
        var resolver = new ProcessMetadataResolver();

        ProcessMetadata? metadata = resolver.ResolveFromWindowHandle(0);

        Assert.Null(metadata);
    }

    [Fact]
    public void GetRunningVisibleApps_ReturnsDeduplicatedNormalizedListWithoutThrowing()
    {
        var resolver = new ProcessMetadataResolver();

        IReadOnlyList<ProcessMetadata> apps = resolver.GetRunningVisibleApps();

        Assert.NotNull(apps);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ProcessMetadata app in apps)
        {
            Assert.False(string.IsNullOrWhiteSpace(app.ExeName));
            Assert.Equal(app.ExeName.ToLowerInvariant(), app.ExeName);
            Assert.True(seen.Add(app.ExeName), $"Duplicate ExeName detected: {app.ExeName}");
        }

        _output.WriteLine($"Running visible apps discovered: {apps.Count}");
    }

    [Theory]
    [InlineData("Battle.net", "battle.net.exe")]
    [InlineData("Minecraft.Windows", "minecraft.windows.exe")]
    [InlineData("Discord", "discord.exe")]
    [InlineData("Spotify.EXE", "spotify.exe")]
    [InlineData("  Battle.net  ", "battle.net.exe")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void LightweightProcessMonitor_NormalizeProcessName_HandlesDottedNames(string? processName, string expected)
    {
        string normalized = LightweightProcessMonitor.NormalizeProcessName(processName);

        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void LightweightProcessMonitor_GetRunningExes_ReturnsNormalizedSetAndStartsStopsCleanly()
    {
        using var monitor = new LightweightProcessMonitor(TimeSpan.FromMilliseconds(200));

        IReadOnlySet<string> exes = monitor.GetRunningExes();
        Assert.NotNull(exes);
        Assert.NotEmpty(exes);
        foreach (string exe in exes)
        {
            Assert.False(string.IsNullOrWhiteSpace(exe));
            Assert.Equal(exe.ToLowerInvariant(), exe);
        }

        monitor.Start();
        monitor.Start(); // idempotent
        monitor.Stop();
        monitor.Stop(); // idempotent
    }

    [Fact]
    public void ForegroundWindowMonitor_StartStopDispose_IsSafeAndIdempotent()
    {
        var resolver = new ProcessMetadataResolver();
        using var monitor = new ForegroundWindowMonitor(resolver);

        _ = monitor.GetCurrentForegroundExe();
        monitor.Start();
        monitor.Start(); // idempotent
        monitor.Stop();
        monitor.Stop(); // idempotent
    }

    [Fact]
    public void WindowsAudioBackend_ReadOnlySmoke_CapturesLiveStateAndDisposesCleanly()
    {
        var resolver = new ProcessMetadataResolver();
        var log = new InMemoryActivityLog();

        using var backend = new WindowsAudioBackend(resolver, log);
        LiveAudioState state = backend.CaptureLiveState();

        Assert.NotNull(state);
        Assert.NotNull(state.RenderDevices);
        Assert.NotNull(state.CaptureDevices);
        Assert.NotNull(state.Sessions);

        _output.WriteLine(
            $"LiveAudioState: Render={state.RenderDevices.Count}, Capture={state.CaptureDevices.Count}, Sessions={state.Sessions.Count}, " +
            $"MasterRender={state.MasterRenderVolume?.ToString() ?? "null"}% (mute={state.MasterRenderMute?.ToString() ?? "null"}), " +
            $"LogEntries={log.Entries.Count}");
    }

    [Fact]
    public void WindowsAudioBackend_ReadOnlySmoke_OnStaThread_CapturesLiveStateAndDisposesWithoutDeadlock()
    {
        ExceptionDispatchInfo? capturedException = null;
        LiveAudioState? capturedState = null;

        var staThread = new Thread(() =>
        {
            try
            {
                Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());

                var resolver = new ProcessMetadataResolver();
                var log = new InMemoryActivityLog();

                using var backend = new WindowsAudioBackend(resolver, log);
                capturedState = backend.CaptureLiveState();
            }
            catch (Exception ex)
            {
                capturedException = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "WindowsAudioBackend-STA-Smoke"
        };

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        bool completed = staThread.Join(TimeSpan.FromSeconds(15));
        Assert.True(completed, "WindowsAudioBackend STA construction, CaptureLiveState, and Dispose timed out (possible COM STA/MTA deadlock).");

        capturedException?.Throw();

        Assert.NotNull(capturedState);
        Assert.NotNull(capturedState.RenderDevices);
        Assert.NotNull(capturedState.CaptureDevices);
        Assert.NotNull(capturedState.Sessions);

        _output.WriteLine(
            $"STA LiveAudioState: Render={capturedState.RenderDevices.Count}, Capture={capturedState.CaptureDevices.Count}, Sessions={capturedState.Sessions.Count}");
    }
}
