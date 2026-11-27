using System.Runtime.InteropServices;
using System.Threading.Channels;
using SoundOutputInputChanger.Audio.Interop;
using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Audio.Services;

public sealed class WindowsAudioBackend : IAudioBackend, IDisposable
{
    private const int HRESULT_ERROR_NOT_FOUND = unchecked((int)0x80070490);
    private const string SystemSoundsExeName = "system";
    private const string SystemSoundsDisplayName = "System Sounds";
    private static readonly TimeSpan SelfWriteSuppressionWindow = TimeSpan.FromMilliseconds(750);

    private readonly ProcessMetadataResolver _resolver;
    private readonly IActivityLog _log;
    private readonly PolicyConfigClient _policyConfig = new();
    private AudioPolicyConfigClient? _audioPolicyConfig;

    private readonly Lock _comSync = new();
    private readonly Lock _suppressionSync = new();
    private readonly Lock _warningSync = new();

    private readonly List<SelfWriteSuppression> _selfWriteSuppressions = [];
    private readonly HashSet<string> _loggedWarnings = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, AudioFlow> _knownDeviceFlows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EndpointSessionSubscription> _endpointSessionSubs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SessionEventSubscription> _sessionSubs = new(StringComparer.Ordinal);
    private readonly Channel<Action> _callbackChannel = Channel.CreateUnbounded<Action>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private IMMDeviceEnumerator? _deviceEnumerator;
    private EndpointNotificationClient? _notificationClient;
    private MasterVolumeSubscription? _renderMasterVolumeSub;
    private MasterVolumeSubscription? _captureMasterVolumeSub;

    private int _disposed;

    public WindowsAudioBackend(ProcessMetadataResolver resolver, IActivityLog log)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _ = Task.Run(ProcessCallbacksAsync);

        try
        {
            // Initialize all long-lived Core Audio / WinRT COM objects in the MTA so STA callers
            // (e.g., WPF UI thread) cannot deadlock with MTA callback handlers on _comSync.
            RunOnMta(InitializeComOnMta);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void InitializeComOnMta()
    {
        _audioPolicyConfig = new AudioPolicyConfigClient();
        _deviceEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        _notificationClient = new EndpointNotificationClient(this);

        int registerHr = _deviceEnumerator.RegisterEndpointNotificationCallback(_notificationClient);
        if (registerHr < 0)
        {
            _log.Warn($"Failed to register Core Audio endpoint notifications (HRESULT 0x{registerHr:X8}).");
            _notificationClient = null;
        }

        if (!_audioPolicyConfig.IsAvailable)
        {
            _log.Warn("Per-application audio routing (IAudioPolicyConfigFactory) is unavailable on this system.");
        }

        lock (_comSync)
        {
            RefreshMasterVolumeSubscriptionLocked(AudioFlow.Render);
            RefreshMasterVolumeSubscriptionLocked(AudioFlow.Capture);
            RefreshEndpointSessionSubscriptionsLocked();
        }
    }

    public event EventHandler<ExternalDeviceChangeEventArgs>? ExternalDefaultDeviceChanged;
    public event EventHandler<DeviceTopologyEventArgs>? DeviceTopologyChanged;
    public event EventHandler<AudioSessionInfo>? SessionCreated;
    public event EventHandler<AudioSessionStateEventArgs>? SessionStateChanged;
    public event EventHandler<ExternalSessionVolumeEventArgs>? ExternalSessionVolumeChanged;
    public event EventHandler<ExternalMasterVolumeEventArgs>? ExternalMasterVolumeChanged;

    public IReadOnlyList<AudioDeviceInfo> GetDevices(AudioFlow flow)
    {
        ThrowIfDisposed();

        lock (_comSync)
        {
            ThrowIfDisposed();
            return GetDevicesLocked(flow);
        }
    }

    public string? GetDefaultDeviceId(AudioFlow flow, AudioRole role)
    {
        ThrowIfDisposed();

        lock (_comSync)
        {
            ThrowIfDisposed();
            return GetDefaultDeviceIdLocked(flow, role);
        }
    }

    public void SetDefaultDevice(string deviceId, AudioRole role)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        AudioFlow? flow = ResolveKnownDeviceFlow(deviceId);
        RecordSelfWriteSuppression(flow, role, deviceId);

        _policyConfig.SetDefaultEndpoint(deviceId, role);
    }

    public (int VolumePercent, bool Mute)? GetMasterVolume(AudioFlow flow)
    {
        ThrowIfDisposed();

        lock (_comSync)
        {
            ThrowIfDisposed();
            return GetMasterVolumeLocked(flow);
        }
    }

    public void SetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute)
    {
        ThrowIfDisposed();

        if (!volumePercent.HasValue && !mute.HasValue)
        {
            return;
        }

        lock (_comSync)
        {
            ThrowIfDisposed();

            IMMDevice? endpoint = TryGetDefaultEndpointLocked(flow, ERole.eMultimedia)
                ?? TryGetDefaultEndpointLocked(flow, ERole.eConsole);
            if (endpoint is null)
            {
                throw new InvalidOperationException($"No active default {flow} audio endpoint is available.");
            }

            IAudioEndpointVolume? volumeControl = null;
            try
            {
                Guid iid = CoreAudioGuids.IID_IAudioEndpointVolume;
                int hr = endpoint.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out object rawVolume);
                if (hr < 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }

                volumeControl = (IAudioEndpointVolume)rawVolume;
                Guid context = CoreAudioGuids.EngineEventContext;

                if (volumePercent.HasValue)
                {
                    float scalar = Math.Clamp(volumePercent.Value, 0, 100) / 100f;
                    int volHr = volumeControl.SetMasterVolumeLevelScalar(scalar, ref context);
                    if (volHr < 0)
                    {
                        Marshal.ThrowExceptionForHR(volHr);
                    }
                }

                if (mute.HasValue)
                {
                    int muteHr = volumeControl.SetMute(mute.Value, ref context);
                    if (muteHr < 0)
                    {
                        Marshal.ThrowExceptionForHR(muteHr);
                    }
                }
            }
            finally
            {
                SafeReleaseComObject(volumeControl);
                SafeReleaseComObject(endpoint);
            }
        }
    }

    public IReadOnlyList<AudioSessionInfo> GetAudioSessions()
    {
        ThrowIfDisposed();

        lock (_comSync)
        {
            ThrowIfDisposed();
            return GetAudioSessionsLocked();
        }
    }

    public void SetSessionVolume(string sessionInstanceId, int? volumePercent, bool? mute)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionInstanceId);

        if (!volumePercent.HasValue && !mute.HasValue)
        {
            return;
        }

        lock (_comSync)
        {
            ThrowIfDisposed();

            if (_sessionSubs.TryGetValue(sessionInstanceId, out SessionEventSubscription? tracked))
            {
                ApplySimpleVolume(tracked.Control, volumePercent, mute);
                return;
            }

            if (TryApplySessionVolumeByEnumerationLocked(sessionInstanceId, volumePercent, mute))
            {
                return;
            }
        }
    }

    public string? GetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role)
    {
        ThrowIfDisposed();

        AudioPolicyConfigClient? audioPolicyConfig = _audioPolicyConfig;
        if (processId <= 0 || audioPolicyConfig is not { IsAvailable: true })
        {
            return null;
        }

        return audioPolicyConfig.GetPersistedDefaultEndpoint(processId, flow, role);
    }

    public void SetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? deviceId)
    {
        ThrowIfDisposed();

        // Never attempt per-app endpoint routing for System Sounds or invalid process IDs.
        if (processId <= 0)
        {
            return;
        }

        AudioPolicyConfigClient? audioPolicyConfig = _audioPolicyConfig;
        if (audioPolicyConfig is not { IsAvailable: true })
        {
            throw new NotSupportedException("Per-application audio routing (IAudioPolicyConfigFactory) is not available on this Windows version.");
        }

        audioPolicyConfig.SetPersistedDefaultEndpoint(processId, flow, role, deviceId);
    }

    public LiveAudioState CaptureLiveState()
    {
        ThrowIfDisposed();

        IReadOnlyList<AudioDeviceInfo> renderDevices;
        IReadOnlyList<AudioDeviceInfo> captureDevices;
        string? defaultRenderMultimedia;
        string? defaultRenderComms;
        string? defaultCaptureMultimedia;
        string? defaultCaptureComms;
        (int VolumePercent, bool Mute)? masterRender;
        (int VolumePercent, bool Mute)? masterCapture;
        IReadOnlyList<AudioSessionInfo> sessions;

        lock (_comSync)
        {
            ThrowIfDisposed();

            renderDevices = GetDevicesLocked(AudioFlow.Render);
            captureDevices = GetDevicesLocked(AudioFlow.Capture);

            defaultRenderMultimedia = GetDefaultDeviceIdLocked(AudioFlow.Render, AudioRole.Multimedia)
                ?? GetDefaultDeviceIdLocked(AudioFlow.Render, AudioRole.Console);
            defaultRenderComms = GetDefaultDeviceIdLocked(AudioFlow.Render, AudioRole.Communications);

            defaultCaptureMultimedia = GetDefaultDeviceIdLocked(AudioFlow.Capture, AudioRole.Multimedia)
                ?? GetDefaultDeviceIdLocked(AudioFlow.Capture, AudioRole.Console);
            defaultCaptureComms = GetDefaultDeviceIdLocked(AudioFlow.Capture, AudioRole.Communications);

            masterRender = GetMasterVolumeLocked(AudioFlow.Render);
            masterCapture = GetMasterVolumeLocked(AudioFlow.Capture);
            sessions = GetAudioSessionsLocked();
        }

        var appRenderRoutes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var appCaptureRoutes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        AudioPolicyConfigClient? audioPolicyConfig = _audioPolicyConfig;
        if (audioPolicyConfig is { IsAvailable: true })
        {
            var inspectedPids = new HashSet<int>();
            foreach (AudioSessionInfo session in sessions)
            {
                if (session.ProcessId <= 0 || !inspectedPids.Add(session.ProcessId))
                {
                    continue;
                }

                string exe = ExeNameNormalizer.Normalize(session.ExeName);
                if (string.IsNullOrEmpty(exe))
                {
                    continue;
                }

                try
                {
                    string? renderRoute = audioPolicyConfig.GetPersistedDefaultEndpoint(
                        session.ProcessId,
                        AudioFlow.Render,
                        AudioRole.Multimedia);

                    if (renderRoute is not null)
                    {
                        appRenderRoutes[exe] = renderRoute;
                    }
                }
                catch
                {
                    // Ignore transient per-process query errors during snapshot capture.
                }

                try
                {
                    string? captureRoute = audioPolicyConfig.GetPersistedDefaultEndpoint(
                        session.ProcessId,
                        AudioFlow.Capture,
                        AudioRole.Multimedia);

                    if (captureRoute is not null)
                    {
                        appCaptureRoutes[exe] = captureRoute;
                    }
                }
                catch
                {
                    // Ignore transient per-process query errors during snapshot capture.
                }
            }
        }

        return new LiveAudioState(
            renderDevices,
            captureDevices,
            defaultRenderMultimedia,
            defaultRenderComms,
            defaultCaptureMultimedia,
            defaultCaptureComms,
            masterRender?.VolumePercent,
            masterRender?.Mute,
            masterCapture?.VolumePercent,
            masterCapture?.Mute,
            sessions,
            appRenderRoutes,
            appCaptureRoutes);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _callbackChannel.Writer.TryComplete();
        RunOnMta(DisposeComResources);
    }

    private bool EnqueueCallback(Action work)
    {
        if (IsDisposed)
        {
            return false;
        }

        return _callbackChannel.Writer.TryWrite(work);
    }

    private async Task ProcessCallbacksAsync()
    {
        await foreach (Action callback in _callbackChannel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                callback();
            }
            catch
            {
                // Keep sequential callback dispatch resilient to individual callback errors.
            }
        }
    }

    private void DisposeComResources()
    {
        lock (_comSync)
        {
            foreach (SessionEventSubscription sub in _sessionSubs.Values)
            {
                DetachSessionSubscription(sub);
            }

            _sessionSubs.Clear();

            foreach (EndpointSessionSubscription sub in _endpointSessionSubs.Values)
            {
                DetachEndpointSessionSubscription(sub);
            }

            _endpointSessionSubs.Clear();

            DetachMasterVolumeSubscription(ref _renderMasterVolumeSub);
            DetachMasterVolumeSubscription(ref _captureMasterVolumeSub);

            if (_deviceEnumerator is not null)
            {
                if (_notificationClient is not null)
                {
                    try
                    {
                        _ = _deviceEnumerator.UnregisterEndpointNotificationCallback(_notificationClient);
                    }
                    catch
                    {
                        // Ignore teardown errors.
                    }
                }

                SafeReleaseComObject(_deviceEnumerator);
                _deviceEnumerator = null;
            }

            _notificationClient = null;
        }

        _audioPolicyConfig?.Dispose();
        _audioPolicyConfig = null;
    }

    private IReadOnlyList<AudioDeviceInfo> GetDevicesLocked(AudioFlow flow)
    {
        if (_deviceEnumerator is null)
        {
            return [];
        }

        string? defaultMultimedia = GetDefaultDeviceIdLocked(flow, AudioRole.Multimedia)
            ?? GetDefaultDeviceIdLocked(flow, AudioRole.Console);
        string? defaultComms = GetDefaultDeviceIdLocked(flow, AudioRole.Communications);

        var devices = new List<AudioDeviceInfo>();
        IMMDeviceCollection? collection = null;
        try
        {
            int hr = _deviceEnumerator.EnumAudioEndpoints(MapFlow(flow), DeviceState.Active, out collection);
            if (hr < 0 || collection is null)
            {
                WarnOnce($"enum-devices-{flow}", $"Failed to enumerate {flow} audio endpoints (HRESULT 0x{hr:X8}).");
                return devices;
            }

            hr = collection.GetCount(out uint count);
            if (hr < 0)
            {
                return devices;
            }

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                IPropertyStore? propertyStore = null;
                try
                {
                    if (collection.Item(i, out device) < 0 || device is null)
                    {
                        continue;
                    }

                    if (device.GetId(out string id) < 0 || string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    _knownDeviceFlows[id] = flow;

                    string friendlyName = id;
                    if (device.OpenPropertyStore(Stgm.Read, out propertyStore) >= 0 && propertyStore is not null)
                    {
                        PropertyKey key = CoreAudioGuids.PKEY_Device_FriendlyName;
                        if (propertyStore.GetValue(ref key, out PropVariant pv) >= 0)
                        {
                            try
                            {
                                string? resolved = pv.GetString();
                                if (!string.IsNullOrWhiteSpace(resolved))
                                {
                                    friendlyName = resolved.Trim();
                                }
                            }
                            finally
                            {
                                pv.Clear();
                            }
                        }
                    }

                    bool isActive = device.GetState(out DeviceState state) >= 0 && state == DeviceState.Active;
                    devices.Add(new AudioDeviceInfo(
                        id,
                        friendlyName,
                        flow,
                        isActive,
                        string.Equals(id, defaultMultimedia, StringComparison.OrdinalIgnoreCase),
                        string.Equals(id, defaultComms, StringComparison.OrdinalIgnoreCase)));
                }
                catch
                {
                    // Skip transient or invalidated devices.
                }
                finally
                {
                    SafeReleaseComObject(propertyStore);
                    SafeReleaseComObject(device);
                }
            }
        }
        finally
        {
            SafeReleaseComObject(collection);
        }

        devices.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FriendlyName, b.FriendlyName));
        return devices;
    }

    private string? GetDefaultDeviceIdLocked(AudioFlow flow, AudioRole role)
    {
        IMMDevice? endpoint = TryGetDefaultEndpointLocked(flow, MapRole(role));
        if (endpoint is null)
        {
            return null;
        }

        try
        {
            if (endpoint.GetId(out string id) >= 0 && !string.IsNullOrWhiteSpace(id))
            {
                _knownDeviceFlows[id] = flow;
                return id;
            }

            return null;
        }
        finally
        {
            SafeReleaseComObject(endpoint);
        }
    }

    private IMMDevice? TryGetDefaultEndpointLocked(AudioFlow flow, ERole role)
    {
        if (_deviceEnumerator is null)
        {
            return null;
        }

        int hr = _deviceEnumerator.GetDefaultAudioEndpoint(MapFlow(flow), role, out IMMDevice endpoint);
        if (hr < 0 || endpoint is null)
        {
            return null;
        }

        return endpoint;
    }

    private (int VolumePercent, bool Mute)? GetMasterVolumeLocked(AudioFlow flow)
    {
        IMMDevice? endpoint = TryGetDefaultEndpointLocked(flow, ERole.eMultimedia)
            ?? TryGetDefaultEndpointLocked(flow, ERole.eConsole);
        if (endpoint is null)
        {
            return null;
        }

        IAudioEndpointVolume? volumeControl = null;
        try
        {
            Guid iid = CoreAudioGuids.IID_IAudioEndpointVolume;
            int hr = endpoint.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out object rawVolume);
            if (hr < 0 || rawVolume is null)
            {
                WarnOnce($"master-vol-activate-{flow}", $"Could not activate IAudioEndpointVolume for default {flow} endpoint (HRESULT 0x{hr:X8}).");
                return null;
            }

            volumeControl = (IAudioEndpointVolume)rawVolume;
            if (volumeControl.GetMasterVolumeLevelScalar(out float scalar) < 0 ||
                volumeControl.GetMute(out bool mute) < 0)
            {
                return null;
            }

            return (ScalarToPercent(scalar), mute);
        }
        catch (Exception ex)
        {
            WarnOnce($"master-vol-read-{flow}", $"Could not read master {flow} volume: {ex.Message}");
            return null;
        }
        finally
        {
            SafeReleaseComObject(volumeControl);
            SafeReleaseComObject(endpoint);
        }
    }

    private IReadOnlyList<AudioSessionInfo> GetAudioSessionsLocked()
    {
        var results = new List<AudioSessionInfo>();
        var seenInstanceIds = new HashSet<string>(StringComparer.Ordinal);

        EnumerateSessionsForFlowLocked(AudioFlow.Render, results, seenInstanceIds);
        EnumerateSessionsForFlowLocked(AudioFlow.Capture, results, seenInstanceIds);

        return results;
    }

    private void EnumerateSessionsForFlowLocked(
        AudioFlow flow,
        List<AudioSessionInfo> results,
        HashSet<string> seenInstanceIds)
    {
        if (_deviceEnumerator is null)
        {
            return;
        }

        IMMDeviceCollection? collection = null;
        try
        {
            int hr = _deviceEnumerator.EnumAudioEndpoints(MapFlow(flow), DeviceState.Active, out collection);
            if (hr < 0 || collection is null)
            {
                return;
            }

            if (collection.GetCount(out uint deviceCount) < 0)
            {
                return;
            }

            for (uint i = 0; i < deviceCount; i++)
            {
                IMMDevice? device = null;
                IAudioSessionManager2? sessionManager = null;
                IAudioSessionEnumerator? sessionEnum = null;
                try
                {
                    if (collection.Item(i, out device) < 0 || device is null)
                    {
                        continue;
                    }

                    if (device.GetId(out string deviceId) < 0 || string.IsNullOrWhiteSpace(deviceId))
                    {
                        continue;
                    }

                    _knownDeviceFlows[deviceId] = flow;

                    Guid iid = CoreAudioGuids.IID_IAudioSessionManager2;
                    int activateHr = device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out object rawManager);
                    if (activateHr < 0 || rawManager is null)
                    {
                        WarnOnce(
                            $"session-mgr-{deviceId}",
                            $"Skipping audio sessions for {flow} endpoint '{deviceId}': IAudioSessionManager2 activation returned HRESULT 0x{activateHr:X8}.");
                        continue;
                    }

                    sessionManager = (IAudioSessionManager2)rawManager;
                    int enumHr = sessionManager.GetSessionEnumerator(out sessionEnum);
                    if (enumHr < 0 || sessionEnum is null)
                    {
                        WarnOnce(
                            $"session-enum-{deviceId}",
                            $"Skipping audio sessions for {flow} endpoint '{deviceId}': GetSessionEnumerator returned HRESULT 0x{enumHr:X8}.");
                        continue;
                    }

                    if (sessionEnum.GetCount(out int sessionCount) < 0)
                    {
                        continue;
                    }

                    for (int s = 0; s < sessionCount; s++)
                    {
                        IAudioSessionControl? control = null;
                        try
                        {
                            if (sessionEnum.GetSession(s, out control) < 0 || control is null)
                            {
                                continue;
                            }

                            if (control is not IAudioSessionControl2 control2)
                            {
                                continue;
                            }

                            AudioSessionInfo? info = TryReadSessionInfo(control2, flow, deviceId);
                            if (info is not null && seenInstanceIds.Add(info.SessionInstanceId))
                            {
                                results.Add(info);
                            }
                        }
                        catch
                        {
                            // Skip expired or inaccessible sessions.
                        }
                        finally
                        {
                            SafeReleaseComObject(control);
                        }
                    }
                }
                catch (Exception ex)
                {
                    WarnOnce($"session-scan-{flow}-{i}", $"Failed to inspect audio sessions on {flow} endpoint #{i}: {ex.Message}");
                }
                finally
                {
                    SafeReleaseComObject(sessionEnum);
                    SafeReleaseComObject(sessionManager);
                    SafeReleaseComObject(device);
                }
            }
        }
        finally
        {
            SafeReleaseComObject(collection);
        }
    }

    private bool TryApplySessionVolumeByEnumerationLocked(
        string sessionInstanceId,
        int? volumePercent,
        bool? mute)
    {
        if (_deviceEnumerator is null)
        {
            return false;
        }

        foreach (AudioFlow flow in new[] { AudioFlow.Render, AudioFlow.Capture })
        {
            IMMDeviceCollection? collection = null;
            try
            {
                if (_deviceEnumerator.EnumAudioEndpoints(MapFlow(flow), DeviceState.Active, out collection) < 0 ||
                    collection is null ||
                    collection.GetCount(out uint deviceCount) < 0)
                {
                    continue;
                }

                for (uint i = 0; i < deviceCount; i++)
                {
                    IMMDevice? device = null;
                    IAudioSessionManager2? sessionManager = null;
                    IAudioSessionEnumerator? sessionEnum = null;
                    try
                    {
                        if (collection.Item(i, out device) < 0 || device is null)
                        {
                            continue;
                        }

                        Guid iid = CoreAudioGuids.IID_IAudioSessionManager2;
                        if (device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out object rawManager) < 0 ||
                            rawManager is null)
                        {
                            continue;
                        }

                        sessionManager = (IAudioSessionManager2)rawManager;
                        if (sessionManager.GetSessionEnumerator(out sessionEnum) < 0 ||
                            sessionEnum is null ||
                            sessionEnum.GetCount(out int sessionCount) < 0)
                        {
                            continue;
                        }

                        for (int s = 0; s < sessionCount; s++)
                        {
                            IAudioSessionControl? control = null;
                            try
                            {
                                if (sessionEnum.GetSession(s, out control) < 0 || control is not IAudioSessionControl2 control2)
                                {
                                    continue;
                                }

                                string? id = TryGetSessionInstanceId(control2);
                                if (string.Equals(id, sessionInstanceId, StringComparison.Ordinal))
                                {
                                    ApplySimpleVolume(control2, volumePercent, mute);
                                    return true;
                                }
                            }
                            finally
                            {
                                SafeReleaseComObject(control);
                            }
                        }
                    }
                    finally
                    {
                        SafeReleaseComObject(sessionEnum);
                        SafeReleaseComObject(sessionManager);
                        SafeReleaseComObject(device);
                    }
                }
            }
            finally
            {
                SafeReleaseComObject(collection);
            }
        }

        return false;
    }

    private static void ApplySimpleVolume(IAudioSessionControl2 control2, int? volumePercent, bool? mute)
    {
        if (control2 is not ISimpleAudioVolume simpleVolume)
        {
            throw new InvalidOperationException("Audio session does not expose ISimpleAudioVolume.");
        }

        Guid context = CoreAudioGuids.EngineEventContext;
        if (volumePercent.HasValue)
        {
            float scalar = Math.Clamp(volumePercent.Value, 0, 100) / 100f;
            int volHr = simpleVolume.SetMasterVolume(scalar, ref context);
            if (volHr < 0)
            {
                Marshal.ThrowExceptionForHR(volHr);
            }
        }

        if (mute.HasValue)
        {
            int muteHr = simpleVolume.SetMute(mute.Value, ref context);
            if (muteHr < 0)
            {
                Marshal.ThrowExceptionForHR(muteHr);
            }
        }
    }

    private AudioSessionInfo? TryReadSessionInfo(IAudioSessionControl2 control2, AudioFlow flow, string deviceId)
    {
        if (control2.GetState(out AudioSessionState state) < 0 || state == AudioSessionState.Expired)
        {
            return null;
        }

        string? instanceId = TryGetSessionInstanceId(control2);
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return null;
        }

        bool isSystemSounds = control2.IsSystemSoundsSession() == 0;
        int processId = 0;
        if (!isSystemSounds && control2.GetProcessId(out uint rawPid) >= 0)
        {
            processId = unchecked((int)rawPid);
            if (processId == 0)
            {
                isSystemSounds = true;
            }
        }

        string exeName;
        string displayName;

        if (isSystemSounds)
        {
            processId = 0;
            exeName = SystemSoundsExeName;
            displayName = SystemSoundsDisplayName;
        }
        else
        {
            ProcessMetadata? metadata = _resolver.ResolveFromProcessId(processId);
            exeName = metadata?.ExeName ?? string.Empty;

            string? rawDisplay = control2.GetDisplayName(out string dn) >= 0 ? dn : null;
            if (!string.IsNullOrWhiteSpace(rawDisplay) && !rawDisplay.StartsWith('@'))
            {
                displayName = rawDisplay.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(metadata?.DisplayName))
            {
                displayName = metadata.DisplayName;
            }
            else if (!string.IsNullOrEmpty(exeName))
            {
                displayName = exeName;
            }
            else
            {
                displayName = $"PID {processId}";
            }
        }

        string? iconPath = control2.GetIconPath(out string rawIcon) >= 0 && !string.IsNullOrWhiteSpace(rawIcon)
            ? rawIcon.Trim()
            : null;

        int volumePercent = 100;
        bool mute = false;
        if (control2 is ISimpleAudioVolume simpleVolume)
        {
            if (simpleVolume.GetMasterVolume(out float scalar) >= 0)
            {
                volumePercent = ScalarToPercent(scalar);
            }

            if (simpleVolume.GetMute(out bool muted) >= 0)
            {
                mute = muted;
            }
        }

        return new AudioSessionInfo(
            instanceId,
            processId,
            exeName,
            displayName,
            flow,
            deviceId,
            state == AudioSessionState.Active,
            volumePercent,
            mute,
            iconPath);
    }

    private static string? TryGetSessionInstanceId(IAudioSessionControl2 control2)
    {
        if (control2.GetSessionInstanceIdentifier(out string instanceId) >= 0 && !string.IsNullOrWhiteSpace(instanceId))
        {
            return instanceId;
        }

        if (control2.GetSessionIdentifier(out string sessionId) >= 0 && !string.IsNullOrWhiteSpace(sessionId))
        {
            return sessionId;
        }

        return null;
    }

    private void RefreshMasterVolumeSubscriptionLocked(AudioFlow flow)
    {
        if (IsDisposed || _deviceEnumerator is null)
        {
            return;
        }

        ref MasterVolumeSubscription? slot = ref flow == AudioFlow.Render
            ? ref _renderMasterVolumeSub
            : ref _captureMasterVolumeSub;

        IMMDevice? endpoint = TryGetDefaultEndpointLocked(flow, ERole.eMultimedia)
            ?? TryGetDefaultEndpointLocked(flow, ERole.eConsole);

        if (endpoint is null)
        {
            DetachMasterVolumeSubscription(ref slot);
            return;
        }

        IAudioEndpointVolume? volumeControl = null;
        try
        {
            if (endpoint.GetId(out string deviceId) < 0 || string.IsNullOrWhiteSpace(deviceId))
            {
                DetachMasterVolumeSubscription(ref slot);
                return;
            }

            _knownDeviceFlows[deviceId] = flow;

            if (slot is not null && string.Equals(slot.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            DetachMasterVolumeSubscription(ref slot);

            Guid iid = CoreAudioGuids.IID_IAudioEndpointVolume;
            int hr = endpoint.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out object rawVolume);
            if (hr < 0 || rawVolume is null)
            {
                if (hr != HRESULT_ERROR_NOT_FOUND)
                {
                    WarnOnce(
                        $"master-sub-{flow}-{deviceId}",
                        $"Could not subscribe to master {flow} volume changes on '{deviceId}' (HRESULT 0x{hr:X8}).");
                }

                return;
            }

            volumeControl = (IAudioEndpointVolume)rawVolume;
            var callback = new MasterVolumeCallback(this, flow);
            int regHr = volumeControl.RegisterControlChangeNotify(callback);
            if (regHr < 0)
            {
                WarnOnce(
                    $"master-reg-{flow}-{deviceId}",
                    $"RegisterControlChangeNotify failed for {flow} endpoint '{deviceId}' (HRESULT 0x{regHr:X8}).");
                return;
            }

            slot = new MasterVolumeSubscription(flow, deviceId, volumeControl, callback);
            volumeControl = null; // Ownership transferred to slot.
        }
        catch (Exception ex)
        {
            WarnOnce($"master-sub-ex-{flow}", $"Failed to subscribe to master {flow} volume callback: {ex.Message}");
        }
        finally
        {
            SafeReleaseComObject(volumeControl);
            SafeReleaseComObject(endpoint);
        }
    }

    private void RefreshEndpointSessionSubscriptionsLocked()
    {
        if (IsDisposed || _deviceEnumerator is null)
        {
            return;
        }

        var activeEndpointIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        SubscribeEndpointsForFlowLocked(AudioFlow.Render, activeEndpointIds);
        SubscribeEndpointsForFlowLocked(AudioFlow.Capture, activeEndpointIds);

        var staleEndpointIds = _endpointSessionSubs.Keys
            .Where(id => !activeEndpointIds.Contains(id))
            .ToArray();

        foreach (string staleId in staleEndpointIds)
        {
            if (_endpointSessionSubs.Remove(staleId, out EndpointSessionSubscription? sub))
            {
                DetachEndpointSessionSubscription(sub);
            }
        }

        var staleSessionIds = _sessionSubs.Values
            .Where(s => !activeEndpointIds.Contains(s.DeviceId))
            .Select(s => s.SessionInstanceId)
            .ToArray();

        foreach (string staleSessionId in staleSessionIds)
        {
            if (_sessionSubs.Remove(staleSessionId, out SessionEventSubscription? sessionSub))
            {
                DetachSessionSubscription(sessionSub);
            }
        }
    }

    private void SubscribeEndpointsForFlowLocked(AudioFlow flow, HashSet<string> activeEndpointIds)
    {
        if (_deviceEnumerator is null)
        {
            return;
        }

        IMMDeviceCollection? collection = null;
        try
        {
            int hr = _deviceEnumerator.EnumAudioEndpoints(MapFlow(flow), DeviceState.Active, out collection);
            if (hr < 0 || collection is null || collection.GetCount(out uint count) < 0)
            {
                return;
            }

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                IAudioSessionManager2? sessionManager = null;
                IAudioSessionEnumerator? sessionEnum = null;
                try
                {
                    if (collection.Item(i, out device) < 0 || device is null)
                    {
                        continue;
                    }

                    if (device.GetId(out string deviceId) < 0 || string.IsNullOrWhiteSpace(deviceId))
                    {
                        continue;
                    }

                    _knownDeviceFlows[deviceId] = flow;
                    activeEndpointIds.Add(deviceId);

                    if (_endpointSessionSubs.ContainsKey(deviceId))
                    {
                        continue;
                    }

                    Guid iid = CoreAudioGuids.IID_IAudioSessionManager2;
                    int activateHr = device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out object rawManager);
                    if (activateHr < 0 || rawManager is null)
                    {
                        WarnOnce(
                            $"session-sub-activate-{deviceId}",
                            $"Skipping session subscription on {flow} endpoint '{deviceId}': IAudioSessionManager2 activation returned HRESULT 0x{activateHr:X8}.");
                        continue;
                    }

                    sessionManager = (IAudioSessionManager2)rawManager;
                    var notification = new SessionManagerNotification(this, flow, deviceId);
                    int regHr = sessionManager.RegisterSessionNotification(notification);
                    if (regHr < 0)
                    {
                        WarnOnce(
                            $"session-sub-reg-{deviceId}",
                            $"RegisterSessionNotification failed for {flow} endpoint '{deviceId}' (HRESULT 0x{regHr:X8}).");
                        continue;
                    }

                    IAudioSessionManager2 registeredManager = sessionManager;
                    _endpointSessionSubs[deviceId] = new EndpointSessionSubscription(deviceId, flow, registeredManager, notification);
                    sessionManager = null; // Ownership transferred immediately after registration succeeds.

                    // Calling GetSessionEnumerator and GetCount activates WASAPI session creation notifications
                    // and lets us subscribe to all currently live sessions on this endpoint.
                    if (registeredManager.GetSessionEnumerator(out sessionEnum) >= 0 &&
                        sessionEnum is not null &&
                        sessionEnum.GetCount(out int sessionCount) >= 0)
                    {
                        for (int s = 0; s < sessionCount; s++)
                        {
                            IAudioSessionControl? control = null;
                            bool retained = false;
                            try
                            {
                                if (sessionEnum.GetSession(s, out control) >= 0 && control is not null)
                                {
                                    retained = TrySubscribeSessionControlLocked(control, flow, deviceId, out _);
                                }
                            }
                            catch
                            {
                                // Skip expired or inaccessible sessions.
                            }
                            finally
                            {
                                if (!retained)
                                {
                                    SafeReleaseComObject(control);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    WarnOnce($"session-sub-ex-{flow}-{i}", $"Failed to subscribe to sessions on {flow} endpoint #{i}: {ex.Message}");
                }
                finally
                {
                    SafeReleaseComObject(sessionEnum);
                    SafeReleaseComObject(sessionManager);
                    SafeReleaseComObject(device);
                }
            }
        }
        finally
        {
            SafeReleaseComObject(collection);
        }
    }

    private bool TrySubscribeSessionControlLocked(
        IAudioSessionControl control,
        AudioFlow flow,
        string deviceId,
        out AudioSessionInfo? sessionInfo)
    {
        sessionInfo = null;

        if (IsDisposed || control is not IAudioSessionControl2 control2)
        {
            return false;
        }

        AudioSessionInfo? info = TryReadSessionInfo(control2, flow, deviceId);
        if (info is null)
        {
            return false;
        }

        if (_sessionSubs.ContainsKey(info.SessionInstanceId))
        {
            return false;
        }

        sessionInfo = info;

        var callback = new SessionEventsCallback(
            this,
            info.SessionInstanceId,
            info.ProcessId,
            info.ExeName,
            flow);

        int hr = control2.RegisterAudioSessionNotification(callback);
        if (hr < 0)
        {
            WarnOnce(
                $"session-events-reg-{info.SessionInstanceId}",
                $"RegisterAudioSessionNotification failed for '{info.ExeName}' (HRESULT 0x{hr:X8}).");
            return false;
        }

        _sessionSubs[info.SessionInstanceId] = new SessionEventSubscription(
            info.SessionInstanceId,
            info.ProcessId,
            info.ExeName,
            flow,
            deviceId,
            control2,
            callback);

        return true;
    }

    private void OnDefaultDeviceChangedAsync(EDataFlow rawFlow, ERole rawRole, string? newDeviceId)
    {
        if (IsDisposed)
        {
            return;
        }

        AudioFlow flow = UnmapFlow(rawFlow);
        AudioRole role = UnmapRole(rawRole);

        if (!string.IsNullOrWhiteSpace(newDeviceId))
        {
            lock (_comSync)
            {
                if (IsDisposed)
                {
                    return;
                }

                _knownDeviceFlows[newDeviceId] = flow;

                if (role is AudioRole.Multimedia or AudioRole.Console)
                {
                    RefreshMasterVolumeSubscriptionLocked(flow);
                }
            }
        }
        else if (role is AudioRole.Multimedia or AudioRole.Console)
        {
            lock (_comSync)
            {
                if (IsDisposed)
                {
                    return;
                }

                RefreshMasterVolumeSubscriptionLocked(flow);
            }
        }

        if (IsSelfWriteSuppressed(flow, role, newDeviceId))
        {
            return;
        }

        RaiseSafe(() => ExternalDefaultDeviceChanged?.Invoke(
            this,
            new ExternalDeviceChangeEventArgs(flow, role, newDeviceId)));
    }

    private void OnDeviceTopologyChangedAsync(string deviceId, bool isActive)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        AudioFlow flow;
        lock (_comSync)
        {
            if (IsDisposed)
            {
                return;
            }

            RefreshEndpointSessionSubscriptionsLocked();
            RefreshMasterVolumeSubscriptionLocked(AudioFlow.Render);
            RefreshMasterVolumeSubscriptionLocked(AudioFlow.Capture);

            flow = ResolveKnownDeviceFlowLocked(deviceId) ?? AudioFlow.Render;
        }

        RaiseSafe(() => DeviceTopologyChanged?.Invoke(
            this,
            new DeviceTopologyEventArgs(deviceId, flow, isActive)));
    }

    private void OnSessionCreatedAsync(IAudioSessionControl newSession, AudioFlow flow, string deviceId)
    {
        AudioSessionInfo? createdInfo = null;
        bool retained = false;

        try
        {
            lock (_comSync)
            {
                if (IsDisposed)
                {
                    return;
                }

                retained = TrySubscribeSessionControlLocked(newSession, flow, deviceId, out createdInfo);
            }
        }
        catch
        {
            // Ignore transient failures on newly created sessions.
        }
        finally
        {
            if (!retained)
            {
                SafeReleaseComObject(newSession);
            }
        }

        if (createdInfo is not null && !IsDisposed)
        {
            RaiseSafe(() => SessionCreated?.Invoke(this, createdInfo));
        }
    }

    private void OnSessionStateChangedAsync(
        string sessionInstanceId,
        int processId,
        string exeName,
        AudioFlow flow,
        AudioSessionState newState)
    {
        if (IsDisposed)
        {
            return;
        }

        if (newState == AudioSessionState.Expired)
        {
            lock (_comSync)
            {
                if (_sessionSubs.Remove(sessionInstanceId, out SessionEventSubscription? sub))
                {
                    DetachSessionSubscription(sub);
                }
            }
        }

        RaiseSafe(() => SessionStateChanged?.Invoke(
            this,
            new AudioSessionStateEventArgs(
                sessionInstanceId,
                processId,
                exeName,
                flow,
                newState == AudioSessionState.Active)));
    }

    private void OnSessionDisconnectedAsync(
        string sessionInstanceId,
        int processId,
        string exeName,
        AudioFlow flow)
    {
        if (IsDisposed)
        {
            return;
        }

        lock (_comSync)
        {
            if (_sessionSubs.Remove(sessionInstanceId, out SessionEventSubscription? sub))
            {
                DetachSessionSubscription(sub);
            }
        }

        RaiseSafe(() => SessionStateChanged?.Invoke(
            this,
            new AudioSessionStateEventArgs(sessionInstanceId, processId, exeName, flow, IsActive: false)));
    }

    private void OnExternalSessionVolumeChangedAsync(
        string sessionInstanceId,
        int processId,
        string exeName,
        int volumePercent,
        bool mute)
    {
        if (IsDisposed)
        {
            return;
        }

        RaiseSafe(() => ExternalSessionVolumeChanged?.Invoke(
            this,
            new ExternalSessionVolumeEventArgs(sessionInstanceId, processId, exeName, volumePercent, mute)));
    }

    private void OnExternalMasterVolumeChangedAsync(AudioFlow flow, int volumePercent, bool mute)
    {
        if (IsDisposed)
        {
            return;
        }

        RaiseSafe(() => ExternalMasterVolumeChanged?.Invoke(
            this,
            new ExternalMasterVolumeEventArgs(flow, volumePercent, mute)));
    }

    private void RecordSelfWriteSuppression(AudioFlow? flow, AudioRole role, string deviceId)
    {
        DateTime now = DateTime.UtcNow;
        DateTime expiresUtc = now + SelfWriteSuppressionWindow;

        lock (_suppressionSync)
        {
            _selfWriteSuppressions.RemoveAll(entry => entry.ExpiresUtc <= now);
            _selfWriteSuppressions.Add(new SelfWriteSuppression(flow, role, deviceId, expiresUtc));
        }
    }

    private bool IsSelfWriteSuppressed(AudioFlow flow, AudioRole role, string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return false;
        }

        DateTime now = DateTime.UtcNow;
        lock (_suppressionSync)
        {
            _selfWriteSuppressions.RemoveAll(entry => entry.ExpiresUtc <= now);
            foreach (SelfWriteSuppression entry in _selfWriteSuppressions)
            {
                bool roleMatches = entry.Role == role ||
                    (entry.Role is AudioRole.Console or AudioRole.Multimedia &&
                     role is AudioRole.Console or AudioRole.Multimedia);

                if (roleMatches &&
                    (entry.Flow is null || entry.Flow == flow) &&
                    string.Equals(entry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private AudioFlow? ResolveKnownDeviceFlow(string deviceId)
    {
        lock (_comSync)
        {
            return ResolveKnownDeviceFlowLocked(deviceId);
        }
    }

    private AudioFlow? ResolveKnownDeviceFlowLocked(string deviceId)
    {
        if (_knownDeviceFlows.TryGetValue(deviceId, out AudioFlow cached))
        {
            return cached;
        }

        // Core Audio endpoint IDs begin with "{0.0.0." for Render and "{0.0.1." for Capture.
        if (deviceId.StartsWith("{0.0.0.", StringComparison.OrdinalIgnoreCase))
        {
            return AudioFlow.Render;
        }

        if (deviceId.StartsWith("{0.0.1.", StringComparison.OrdinalIgnoreCase))
        {
            return AudioFlow.Capture;
        }

        return null;
    }

    private void WarnOnce(string key, string message)
    {
        bool shouldLog;
        lock (_warningSync)
        {
            shouldLog = _loggedWarnings.Add(key);
        }

        if (shouldLog)
        {
            _log.Warn(message);
        }
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    private static void DetachMasterVolumeSubscription(ref MasterVolumeSubscription? subscription)
    {
        if (subscription is null)
        {
            return;
        }

        try
        {
            _ = subscription.EndpointVolume.UnregisterControlChangeNotify(subscription.Callback);
        }
        catch
        {
            // Ignore teardown errors on invalidated endpoints.
        }

        SafeReleaseComObject(subscription.EndpointVolume);
        subscription = null;
    }

    private static void DetachEndpointSessionSubscription(EndpointSessionSubscription subscription)
    {
        try
        {
            _ = subscription.SessionManager.UnregisterSessionNotification(subscription.Notification);
        }
        catch
        {
            // Ignore teardown errors on invalidated endpoints.
        }

        SafeReleaseComObject(subscription.SessionManager);
    }

    private static void DetachSessionSubscription(SessionEventSubscription subscription)
    {
        try
        {
            _ = subscription.Control.UnregisterAudioSessionNotification(subscription.Callback);
        }
        catch
        {
            // Ignore teardown errors on expired sessions.
        }

        SafeReleaseComObject(subscription.Control);
    }

    private static void RunOnMta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            Task.Run(action).GetAwaiter().GetResult();
            return;
        }

        action();
    }

    private static void SafeReleaseComObject(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.ReleaseComObject(comObject);
            }
            catch
            {
                // Ignore COM teardown errors.
            }
        }
    }

    private static void RaiseSafe(Action action)
    {
        try
        {
            action();
        }
        catch
        {
            // Keep background notification dispatch resilient to subscriber exceptions.
        }
    }

    private static int ScalarToPercent(float scalar)
    {
        return Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
    }

    private static EDataFlow MapFlow(AudioFlow flow) => flow switch
    {
        AudioFlow.Render => EDataFlow.eRender,
        AudioFlow.Capture => EDataFlow.eCapture,
        _ => throw new ArgumentOutOfRangeException(nameof(flow), flow, "Unsupported audio flow.")
    };

    private static AudioFlow UnmapFlow(EDataFlow flow) => flow switch
    {
        EDataFlow.eCapture => AudioFlow.Capture,
        _ => AudioFlow.Render
    };

    private static ERole MapRole(AudioRole role) => role switch
    {
        AudioRole.Console => ERole.eConsole,
        AudioRole.Multimedia => ERole.eMultimedia,
        AudioRole.Communications => ERole.eCommunications,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported audio role.")
    };

    private static AudioRole UnmapRole(ERole role) => role switch
    {
        ERole.eConsole => AudioRole.Console,
        ERole.eCommunications => AudioRole.Communications,
        _ => AudioRole.Multimedia
    };

    private readonly record struct SelfWriteSuppression(
        AudioFlow? Flow,
        AudioRole Role,
        string DeviceId,
        DateTime ExpiresUtc);

    private sealed record MasterVolumeSubscription(
        AudioFlow Flow,
        string DeviceId,
        IAudioEndpointVolume EndpointVolume,
        MasterVolumeCallback Callback);

    private sealed record EndpointSessionSubscription(
        string DeviceId,
        AudioFlow Flow,
        IAudioSessionManager2 SessionManager,
        SessionManagerNotification Notification);

    private sealed record SessionEventSubscription(
        string SessionInstanceId,
        int ProcessId,
        string ExeName,
        AudioFlow Flow,
        string DeviceId,
        IAudioSessionControl2 Control,
        SessionEventsCallback Callback);

    private sealed class EndpointNotificationClient : IMMNotificationClient
    {
        private readonly WindowsAudioBackend _owner;

        public EndpointNotificationClient(WindowsAudioBackend owner)
        {
            _owner = owner;
        }

        public int OnDeviceStateChanged(string pwstrDeviceId, DeviceState dwNewState)
        {
            if (!_owner.IsDisposed)
            {
                bool isActive = dwNewState == DeviceState.Active;
                _owner.EnqueueCallback(() => _owner.OnDeviceTopologyChangedAsync(pwstrDeviceId, isActive));
            }

            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            if (!_owner.IsDisposed)
            {
                _owner.EnqueueCallback(() => _owner.OnDeviceTopologyChangedAsync(pwstrDeviceId, isActive: true));
            }

            return 0;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            if (!_owner.IsDisposed)
            {
                _owner.EnqueueCallback(() => _owner.OnDeviceTopologyChangedAsync(pwstrDeviceId, isActive: false));
            }

            return 0;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? pwstrDefaultDeviceId)
        {
            if (!_owner.IsDisposed)
            {
                _owner.EnqueueCallback(() => _owner.OnDefaultDeviceChangedAsync(flow, role, pwstrDefaultDeviceId));
            }

            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            return 0;
        }
    }

    private sealed class MasterVolumeCallback : IAudioEndpointVolumeCallback
    {
        private readonly WindowsAudioBackend _owner;
        private readonly AudioFlow _flow;

        public MasterVolumeCallback(WindowsAudioBackend owner, AudioFlow flow)
        {
            _owner = owner;
            _flow = flow;
        }

        public int OnNotify(IntPtr pNotify)
        {
            if (_owner.IsDisposed || pNotify == IntPtr.Zero)
            {
                return 0;
            }

            try
            {
                // Marshal synchronously because pNotify is only valid for the duration of OnNotify.
                AudioVolumeNotificationData data = Marshal.PtrToStructure<AudioVolumeNotificationData>(pNotify);
                if (data.guidEventContext == CoreAudioGuids.EngineEventContext)
                {
                    return 0;
                }

                int volumePercent = ScalarToPercent(data.fMasterVolume);
                bool mute = data.bMuted;
                _owner.EnqueueCallback(() => _owner.OnExternalMasterVolumeChangedAsync(_flow, volumePercent, mute));
            }
            catch
            {
                // Never propagate exceptions back to Core Audio.
            }

            return 0;
        }
    }

    private sealed class SessionManagerNotification : IAudioSessionNotification
    {
        private readonly WindowsAudioBackend _owner;
        private readonly AudioFlow _flow;
        private readonly string _deviceId;

        public SessionManagerNotification(WindowsAudioBackend owner, AudioFlow flow, string deviceId)
        {
            _owner = owner;
            _flow = flow;
            _deviceId = deviceId;
        }

        public int OnSessionCreated(IAudioSessionControl newSession)
        {
            if (newSession is null)
            {
                return 0;
            }

            if (!_owner.EnqueueCallback(() => _owner.OnSessionCreatedAsync(newSession, _flow, _deviceId)))
            {
                SafeReleaseComObject(newSession);
            }

            return 0;
        }
    }

    private sealed class SessionEventsCallback : IAudioSessionEvents
    {
        private readonly WindowsAudioBackend _owner;
        private readonly string _sessionInstanceId;
        private readonly int _processId;
        private readonly string _exeName;
        private readonly AudioFlow _flow;

        public SessionEventsCallback(
            WindowsAudioBackend owner,
            string sessionInstanceId,
            int processId,
            string exeName,
            AudioFlow flow)
        {
            _owner = owner;
            _sessionInstanceId = sessionInstanceId;
            _processId = processId;
            _exeName = exeName;
            _flow = flow;
        }

        public int OnDisplayNameChanged(string newDisplayName, ref Guid eventContext) => 0;

        public int OnIconPathChanged(string newIconPath, ref Guid eventContext) => 0;

        public int OnSimpleVolumeChanged(float newVolume, bool newMute, ref Guid eventContext)
        {
            if (_owner.IsDisposed || eventContext == CoreAudioGuids.EngineEventContext)
            {
                return 0;
            }

            int volumePercent = ScalarToPercent(newVolume);
            _owner.EnqueueCallback(() => _owner.OnExternalSessionVolumeChangedAsync(
                _sessionInstanceId,
                _processId,
                _exeName,
                volumePercent,
                newMute));

            return 0;
        }

        public int OnChannelVolumeChanged(
            uint channelCount,
            IntPtr newChannelVolumeArray,
            uint changedChannel,
            ref Guid eventContext) => 0;

        public int OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext) => 0;

        public int OnStateChanged(AudioSessionState newState)
        {
            if (!_owner.IsDisposed)
            {
                _owner.EnqueueCallback(() => _owner.OnSessionStateChangedAsync(
                    _sessionInstanceId,
                    _processId,
                    _exeName,
                    _flow,
                    newState));
            }

            return 0;
        }

        public int OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason)
        {
            if (!_owner.IsDisposed)
            {
                _owner.EnqueueCallback(() => _owner.OnSessionDisconnectedAsync(
                    _sessionInstanceId,
                    _processId,
                    _exeName,
                    _flow));
            }

            return 0;
        }
    }
}
