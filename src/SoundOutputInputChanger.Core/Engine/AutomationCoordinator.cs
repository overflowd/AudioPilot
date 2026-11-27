using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Core.Engine;

public sealed record ProfileSwitchedEventArgs(
    string ProfileName,
    string Reason,
    string? TriggerExeName,
    string? ActiveOutputFriendlyName);

public sealed class AutomationCoordinator : IDisposable
{
    private readonly IConfigStore _configStore;
    private readonly IAudioBackend _audioBackend;
    private readonly IForegroundWindowMonitor _foregroundMonitor;
    private readonly IProcessMonitor _processMonitor;
    private readonly IDebounceTimer _debounceTimer;
    private readonly IActivityLog _activityLog;

    private readonly TriggerStateStore _triggerState = new();
    private readonly RuleEvaluator _ruleEvaluator = new();
    private readonly ProfileExecutionEngine _executionEngine;

    private readonly Lock _sync = new();
    private readonly HashSet<string> _userOverriddenSlots = new(StringComparer.Ordinal);
    private readonly HashSet<string> _userOverriddenSessionKeys = new(StringComparer.Ordinal);

    private AppConfig _config = new();
    private RuleDecision _currentDecision = RuleDecision.Idle;
    private bool _isPaused;
    private Guid? _manualLockedProfileId;
    private bool _configLoaded;
    private bool _isStarted;
    private bool _processMonitorRunning;
    private bool _disposed;

    public AutomationCoordinator(
        IConfigStore configStore,
        IAudioBackend audioBackend,
        IForegroundWindowMonitor foregroundMonitor,
        IProcessMonitor processMonitor,
        IDebounceTimer debounceTimer,
        IActivityLog activityLog)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _audioBackend = audioBackend ?? throw new ArgumentNullException(nameof(audioBackend));
        _foregroundMonitor = foregroundMonitor ?? throw new ArgumentNullException(nameof(foregroundMonitor));
        _processMonitor = processMonitor ?? throw new ArgumentNullException(nameof(processMonitor));
        _debounceTimer = debounceTimer ?? throw new ArgumentNullException(nameof(debounceTimer));
        _activityLog = activityLog ?? throw new ArgumentNullException(nameof(activityLog));

        _executionEngine = new ProfileExecutionEngine(_audioBackend, _activityLog);
    }

    public AppConfig Config
    {
        get
        {
            lock (_sync)
            {
                return _config;
            }
        }
    }

    public RuleDecision CurrentDecision
    {
        get
        {
            lock (_sync)
            {
                return _currentDecision;
            }
        }
    }

    public bool IsPaused
    {
        get
        {
            lock (_sync)
            {
                return _isPaused;
            }
        }
    }

    public Guid? ManualLockedProfileId
    {
        get
        {
            lock (_sync)
            {
                return _manualLockedProfileId;
            }
        }
    }

    public event EventHandler<ProfileSwitchedEventArgs>? ProfileSwitched;
    public event EventHandler? StateChanged;

    public void Start()
    {
        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isStarted)
            {
                return;
            }

            if (!_configLoaded)
            {
                _config = _configStore.Load() ?? new AppConfig();
                _configLoaded = true;
            }

            var subscribed = false;
            var foregroundStarted = false;

            try
            {
                SubscribeEventsLocked();
                subscribed = true;

                _foregroundMonitor.Start();
                foregroundStarted = true;

                if (NeedsProcessMonitor(_config))
                {
                    _processMonitor.Start();
                    _processMonitorRunning = true;
                    _triggerState.UpdateRunningExes(SafeGetRunningExes());
                }
                else
                {
                    _triggerState.UpdateRunningExes([]);
                }

                _triggerState.UpdateForegroundExe(SafeGetCurrentForegroundExe());
                RefreshActiveAudioSessionsLocked();

                _isStarted = true;

                EvaluateAndApplyLocked(out switchedArgs, out stateChanged);

                if (_config.PendingRouteResets.Count > 0 && TryApplyPendingRouteResetsForLiveSessionsLocked())
                {
                    stateChanged = true;
                }
            }
            catch
            {
                _isStarted = false;
                _debounceTimer.Cancel();

                if (subscribed)
                {
                    UnsubscribeEventsLocked();
                }

                if (_processMonitorRunning)
                {
                    try
                    {
                        _processMonitor.Stop();
                    }
                    catch
                    {
                        // Best-effort rollback on startup failure.
                    }

                    _processMonitorRunning = false;
                }

                if (foregroundStarted)
                {
                    try
                    {
                        _foregroundMonitor.Stop();
                    }
                    catch
                    {
                        // Best-effort rollback on startup failure.
                    }
                }

                throw;
            }
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            _debounceTimer.Cancel();
            UnsubscribeEventsLocked();

            _foregroundMonitor.Stop();
            if (_processMonitorRunning)
            {
                _processMonitor.Stop();
                _processMonitorRunning = false;
            }

            _isStarted = false;

            if (_configLoaded)
            {
                TrySaveConfig(_config);
            }
        }
    }

    public void SetPaused(bool paused)
    {
        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            if (_isPaused == paused)
            {
                return;
            }

            _isPaused = paused;
            _activityLog.Info(paused ? "Automation paused." : "Automation resumed.");

            if (_isStarted)
            {
                EvaluateAndApplyLocked(out switchedArgs, out _);
            }
            else
            {
                _currentDecision = _currentDecision with { IsPaused = paused };
            }

            stateChanged = true;
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    public void SetManualLock(Guid? profileId)
    {
        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            if (_manualLockedProfileId == profileId)
            {
                return;
            }

            _manualLockedProfileId = profileId;

            if (_isStarted)
            {
                EvaluateAndApplyLocked(out switchedArgs, out _);
            }

            stateChanged = true;
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    public AppConfig GetConfigSnapshot()
    {
        lock (_sync)
        {
            return CloneConfig(_config);
        }
    }

    public void ReloadConfig(AppConfig updatedConfig)
    {
        ArgumentNullException.ThrowIfNull(updatedConfig);

        ProfileSwitchedEventArgs? switchedArgs = null;

        lock (_sync)
        {
            ApplyConfigUpdateLocked(updatedConfig, mergeLivePendingResets: true, out switchedArgs);
        }

        RaiseEvents(switchedArgs, stateChanged: true);
    }

    public void UpdateConfig(Func<AppConfig, AppConfig> buildUpdatedConfig)
    {
        ArgumentNullException.ThrowIfNull(buildUpdatedConfig);

        ProfileSwitchedEventArgs? switchedArgs = null;

        lock (_sync)
        {
            var snapshot = CloneConfig(_config);
            var updatedConfig = buildUpdatedConfig(snapshot)
                ?? throw new InvalidOperationException("Updated configuration cannot be null.");

            ApplyConfigUpdateLocked(updatedConfig, mergeLivePendingResets: false, out switchedArgs);
        }

        RaiseEvents(switchedArgs, stateChanged: true);
    }

    public void NotifyManualDeviceOverride(AudioFlow flow)
    {
        lock (_sync)
        {
            if (!_isStarted || _currentDecision.ProfileId is null)
            {
                return;
            }

            var multimediaSlot = MapDeviceSlotKey(flow, AudioRole.Multimedia);
            var commsSlot = MapDeviceSlotKey(flow, AudioRole.Communications);
            var added = _userOverriddenSlots.Add(multimediaSlot);
            added |= _userOverriddenSlots.Add(commsSlot);

            if (added)
            {
                _activityLog.Info($"Manual Live Mixer {flow} default device change recorded; slot protected while active profile holds.");
            }
        }
    }

    public void NotifyManualDeviceOverride(AudioFlow flow, AudioRole role)
    {
        lock (_sync)
        {
            if (!_isStarted || _currentDecision.ProfileId is null)
            {
                return;
            }

            var slotKey = MapDeviceSlotKey(flow, role);
            if (_userOverriddenSlots.Add(slotKey))
            {
                _activityLog.Info($"Manual Live Mixer {flow} ({role}) default device change recorded; slot protected while active profile holds.");
            }
        }
    }

    public void NotifyManualMasterVolumeOverride(AudioFlow flow)
    {
        lock (_sync)
        {
            if (!_isStarted || _currentDecision.ProfileId is null)
            {
                return;
            }

            var slotKey = flow == AudioFlow.Render ? AudioSlotKeys.MasterRender : AudioSlotKeys.MasterCapture;
            if (_userOverriddenSlots.Add(slotKey))
            {
                _activityLog.Info($"Manual Live Mixer master {flow} volume change recorded; slot protected while active profile holds.");
            }
        }
    }

    public void NotifyManualSessionVolumeOverride(string sessionInstanceId)
    {
        if (string.IsNullOrEmpty(sessionInstanceId))
        {
            return;
        }

        lock (_sync)
        {
            if (!_isStarted || _currentDecision.ProfileId is null)
            {
                return;
            }

            if (_userOverriddenSessionKeys.Add(sessionInstanceId))
            {
                _activityLog.Info($"Manual Live Mixer session volume change recorded for '{sessionInstanceId}'; session will be preserved during unwind.");
            }
        }
    }

    public void Dispose()
    {
        Stop();
        lock (_sync)
        {
            _disposed = true;
        }
    }

    private void SubscribeEventsLocked()
    {
        _foregroundMonitor.ForegroundExeChanged += OnForegroundExeChanged;
        _processMonitor.RunningExesChanged += OnRunningExesChanged;
        _audioBackend.ExternalDefaultDeviceChanged += OnExternalDefaultDeviceChanged;
        _audioBackend.DeviceTopologyChanged += OnDeviceTopologyChanged;
        _audioBackend.SessionCreated += OnSessionCreated;
        _audioBackend.SessionStateChanged += OnSessionStateChanged;
        _audioBackend.ExternalSessionVolumeChanged += OnExternalSessionVolumeChanged;
        _audioBackend.ExternalMasterVolumeChanged += OnExternalMasterVolumeChanged;
    }

    private void UnsubscribeEventsLocked()
    {
        _foregroundMonitor.ForegroundExeChanged -= OnForegroundExeChanged;
        _processMonitor.RunningExesChanged -= OnRunningExesChanged;
        _audioBackend.ExternalDefaultDeviceChanged -= OnExternalDefaultDeviceChanged;
        _audioBackend.DeviceTopologyChanged -= OnDeviceTopologyChanged;
        _audioBackend.SessionCreated -= OnSessionCreated;
        _audioBackend.SessionStateChanged -= OnSessionStateChanged;
        _audioBackend.ExternalSessionVolumeChanged -= OnExternalSessionVolumeChanged;
        _audioBackend.ExternalMasterVolumeChanged -= OnExternalMasterVolumeChanged;
    }

    private void OnForegroundExeChanged(object? sender, string? exeName)
    {
        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            var delayMs = Math.Max(0, _config.Settings.ForegroundDebounceMs);
            _debounceTimer.Schedule(TimeSpan.FromMilliseconds(delayMs), () => OnForegroundDebounced(exeName));
        }
    }

    private void OnForegroundDebounced(string? exeName)
    {
        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            _triggerState.UpdateForegroundExe(exeName);
            EvaluateAndApplyLocked(out switchedArgs, out stateChanged);
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    private void OnRunningExesChanged(object? sender, IReadOnlySet<string> runningExes)
    {
        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            _triggerState.UpdateRunningExes(runningExes);
            EvaluateAndApplyLocked(out switchedArgs, out stateChanged);

            if (_config.PendingRouteResets.Count > 0 &&
                TryApplyPendingRouteResetsForLiveSessionsLocked(NormalizeExeSet(runningExes)))
            {
                stateChanged = true;
            }
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    private void OnSessionCreated(object? sender, AudioSessionInfo session)
    {
        if (session is null)
        {
            return;
        }

        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            RefreshActiveAudioSessionsLocked(createdSession: session);

            var currentActiveProfile = FindProfile(_config, _currentDecision.ProfileId);
            if (_executionEngine.TryApplyPendingRouteResetsForSession(session, _config, currentActiveProfile))
            {
                TrySaveConfig(_config);
                UpdateProcessMonitorStateLocked();
                stateChanged = true;
            }

            var kind = EvaluateAndApplyLocked(out switchedArgs, out var evalStateChanged);
            stateChanged |= evalStateChanged;

            if (kind == TransitionKind.NoChange &&
                !_isPaused &&
                _currentDecision.ProfileId is Guid activePid)
            {
                var activeProfile = FindProfile(_config, activePid);
                if (activeProfile is not null)
                {
                    _executionEngine.ApplyToLateStartingSession(
                        session,
                        activeProfile,
                        _currentDecision.TriggerExeName,
                        _userOverriddenSessionKeys);
                }
            }
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    private void OnSessionStateChanged(object? sender, AudioSessionStateEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        ProfileSwitchedEventArgs? switchedArgs = null;
        var stateChanged = false;

        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            RefreshActiveAudioSessionsLocked(stateChange: e);
            EvaluateAndApplyLocked(out switchedArgs, out stateChanged);
        }

        RaiseEvents(switchedArgs, stateChanged);
    }

    private void OnDeviceTopologyChanged(object? sender, DeviceTopologyEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        var switched = false;

        lock (_sync)
        {
            if (!_isStarted || _isPaused)
            {
                return;
            }

            if (_currentDecision.ProfileId is Guid activePid)
            {
                var activeProfile = FindProfile(_config, activePid);
                if (activeProfile is not null)
                {
                    switched = _executionEngine.ApplyHotplugFallbackForActiveProfile(
                        activeProfile,
                        e.Flow,
                        _userOverriddenSlots);
                }
            }
        }

        if (switched)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnExternalDefaultDeviceChanged(object? sender, ExternalDeviceChangeEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        var stateChanged = false;

        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            if (_currentDecision.ProfileId is not null)
            {
                var slotKey = MapDeviceSlotKey(e.Flow, e.Role);
                if (_userOverriddenSlots.Add(slotKey))
                {
                    _activityLog.Info($"Manual {e.Flow} ({e.Role}) default device change detected; slot protected while active profile holds.");
                }
            }

            stateChanged = true;
        }

        if (stateChanged)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnExternalMasterVolumeChanged(object? sender, ExternalMasterVolumeEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        lock (_sync)
        {
            if (!_isStarted || _currentDecision.ProfileId is null)
            {
                return;
            }

            var slotKey = e.Flow == AudioFlow.Render ? AudioSlotKeys.MasterRender : AudioSlotKeys.MasterCapture;
            if (_userOverriddenSlots.Add(slotKey))
            {
                _activityLog.Info($"Manual master {e.Flow} volume change detected; slot protected while active profile holds.");
            }
        }
    }

    private void OnExternalSessionVolumeChanged(object? sender, ExternalSessionVolumeEventArgs e)
    {
        if (e is null)
        {
            return;
        }

        lock (_sync)
        {
            if (!_isStarted ||
                _currentDecision.ProfileId is null ||
                string.IsNullOrEmpty(e.SessionInstanceId))
            {
                return;
            }

            if (_userOverriddenSessionKeys.Add(e.SessionInstanceId))
            {
                _activityLog.Info($"Manual volume edit detected for '{e.ExeName}'; session will be preserved during unwind.");
            }
        }
    }

    private TransitionKind EvaluateAndApplyLocked(
        out ProfileSwitchedEventArgs? switchedArgs,
        out bool stateChanged)
    {
        switchedArgs = null;
        var previous = _currentDecision;

        var (kind, next) = _ruleEvaluator.Evaluate(
            _config.Rules,
            _triggerState,
            _isPaused,
            _manualLockedProfileId,
            previous);

        if (kind == TransitionKind.NoChange)
        {
            _currentDecision = next;
            stateChanged = previous != next;
            return kind;
        }

        var pendingBefore = _config.PendingRouteResets.ToArray();

        _executionEngine.ApplyTransition(
            kind,
            previous,
            next,
            _config,
            _userOverriddenSlots,
            _userOverriddenSessionKeys);

        _currentDecision = next;

        if (kind != TransitionKind.SharedProfileRuleSwitched)
        {
            _userOverriddenSlots.Clear();
            _userOverriddenSessionKeys.Clear();
        }

        if (!pendingBefore.SequenceEqual(_config.PendingRouteResets))
        {
            TrySaveConfig(_config);
            UpdateProcessMonitorStateLocked();
        }

        switchedArgs = BuildProfileSwitchedEventArgs(kind, next);
        stateChanged = true;
        return kind;
    }

    private ProfileSwitchedEventArgs BuildProfileSwitchedEventArgs(TransitionKind kind, RuleDecision decision)
    {
        var activeOutputName = ResolveActiveOutputFriendlyName();

        if (kind == TransitionKind.RevertedToIdle)
        {
            if (_config.Settings.RevertMode == RevertMode.DefaultProfile)
            {
                var defaultProfile = FindProfile(_config, _config.Settings.DefaultProfileId);
                return new ProfileSwitchedEventArgs(
                    defaultProfile?.Name ?? "Default",
                    "Reverted to default profile",
                    null,
                    activeOutputName);
            }

            return new ProfileSwitchedEventArgs(
                "Previous Snapshot",
                "Reverted to previous snapshot",
                null,
                activeOutputName);
        }

        var profile = FindProfile(_config, decision.ProfileId);
        var profileName = profile?.Name ?? "Unknown";

        var reason = kind switch
        {
            TransitionKind.ManualLockApplied => "Manual lock",
            _ => decision.TriggerMode switch
            {
                TriggerMode.ActiveAudioSession => "Active Audio",
                TriggerMode.ForegroundWindow => "Foreground Window",
                TriggerMode.ProcessRunning => "Process Running",
                _ => "Rule match"
            }
        };

        return new ProfileSwitchedEventArgs(
            profileName,
            reason,
            decision.TriggerExeName,
            activeOutputName);
    }

    private void UpdateProcessMonitorStateLocked()
    {
        var shouldRun = NeedsProcessMonitor(_config);
        if (shouldRun && !_processMonitorRunning)
        {
            _processMonitor.Start();
            _processMonitorRunning = true;
            _triggerState.UpdateRunningExes(SafeGetRunningExes());
        }
        else if (!shouldRun && _processMonitorRunning)
        {
            _processMonitor.Stop();
            _processMonitorRunning = false;
            _triggerState.UpdateRunningExes([]);
        }
    }

    private void RefreshActiveAudioSessionsLocked(
        AudioSessionInfo? createdSession = null,
        AudioSessionStateEventArgs? stateChange = null)
    {
        var sessions = SafeGetAudioSessions();
        if (sessions is null)
        {
            return;
        }

        var activeExes = new HashSet<string>(StringComparer.Ordinal);
        var createdSessionSeen = false;
        var stateChangeSeen = false;

        foreach (var session in sessions)
        {
            if (createdSession is not null &&
                string.Equals(session.SessionInstanceId, createdSession.SessionInstanceId, StringComparison.Ordinal))
            {
                createdSessionSeen = true;
            }

            if (stateChange is not null &&
                string.Equals(session.SessionInstanceId, stateChange.SessionInstanceId, StringComparison.Ordinal))
            {
                stateChangeSeen = true;
            }

            if (session.IsActive)
            {
                var normalized = ExeNameNormalizer.Normalize(session.ExeName);
                if (!string.IsNullOrEmpty(normalized))
                {
                    activeExes.Add(normalized);
                }
            }
        }

        if (!createdSessionSeen && createdSession is not null && createdSession.IsActive)
        {
            var normalized = ExeNameNormalizer.Normalize(createdSession.ExeName);
            if (!string.IsNullOrEmpty(normalized))
            {
                activeExes.Add(normalized);
            }
        }

        if (!stateChangeSeen && stateChange is not null && stateChange.IsActive)
        {
            var normalized = ExeNameNormalizer.Normalize(stateChange.ExeName);
            if (!string.IsNullOrEmpty(normalized))
            {
                activeExes.Add(normalized);
            }
        }

        _triggerState.UpdateActiveAudioSessions(activeExes);
    }

    private void ApplyConfigUpdateLocked(
        AppConfig updatedConfig,
        bool mergeLivePendingResets,
        out ProfileSwitchedEventArgs? switchedArgs)
    {
        switchedArgs = null;

        var candidatePending = mergeLivePendingResets && _configLoaded
            ? MergePendingRouteResets(_config.PendingRouteResets, updatedConfig.PendingRouteResets)
            : updatedConfig.PendingRouteResets.Select(r => r with { }).ToList();

        var candidateConfig = new AppConfig(
            updatedConfig.Profiles.Select(CloneProfile).ToList(),
            updatedConfig.Rules.Select(CloneRule).ToList(),
            CloneSettings(updatedConfig.Settings),
            candidatePending);

        // Persist before mutating in-memory state so a save error never corrupts live coordinator state.
        _configStore.Save(candidateConfig);

        var previousConfig = _config;
        var previousDecision = _currentDecision;

        _config = candidateConfig;
        _configLoaded = true;

        if (_manualLockedProfileId is Guid lockedId &&
            !_config.Profiles.Any(p => p.Id == lockedId))
        {
            _manualLockedProfileId = null;
        }

        if (!_isStarted)
        {
            return;
        }

        UpdateProcessMonitorStateLocked();
        var kind = EvaluateAndApplyLocked(out switchedArgs, out _);

        if (kind == TransitionKind.NoChange &&
            !_isPaused &&
            _currentDecision.ProfileId is Guid activePid)
        {
            var oldProfile = FindProfile(previousConfig, activePid);
            var newProfile = FindProfile(_config, activePid);
            var triggerExeChanged = !string.Equals(
                previousDecision.TriggerExeName,
                _currentDecision.TriggerExeName,
                StringComparison.Ordinal);

            if (newProfile is not null &&
                (oldProfile is null || !AreProfilesAudioEquivalent(oldProfile, newProfile) || triggerExeChanged))
            {
                var pendingBefore = _config.PendingRouteResets.ToArray();

                _executionEngine.ReapplyActiveProfile(
                    _currentDecision,
                    _config,
                    _userOverriddenSessionKeys);

                _userOverriddenSlots.Clear();
                _userOverriddenSessionKeys.Clear();

                if (!pendingBefore.SequenceEqual(_config.PendingRouteResets))
                {
                    TrySaveConfig(_config);
                    UpdateProcessMonitorStateLocked();
                }

                switchedArgs = new ProfileSwitchedEventArgs(
                    newProfile.Name,
                    "Profile updated",
                    _currentDecision.TriggerExeName,
                    ResolveActiveOutputFriendlyName());
            }
        }
    }

    private bool TryApplyPendingRouteResetsForLiveSessionsLocked(IReadOnlySet<string>? filterExes = null)
    {
        if (_config.PendingRouteResets.Count == 0)
        {
            return false;
        }

        var sessions = SafeGetAudioSessions();
        if (sessions is null || sessions.Count == 0)
        {
            return false;
        }

        var currentActiveProfile = FindProfile(_config, _currentDecision.ProfileId);
        var modified = false;

        foreach (var session in sessions)
        {
            if (_config.PendingRouteResets.Count == 0)
            {
                break;
            }

            if (filterExes is not null)
            {
                var normalized = ExeNameNormalizer.Normalize(session.ExeName);
                if (string.IsNullOrEmpty(normalized) || !filterExes.Contains(normalized))
                {
                    continue;
                }
            }

            if (_executionEngine.TryApplyPendingRouteResetsForSession(session, _config, currentActiveProfile))
            {
                modified = true;
            }
        }

        if (modified)
        {
            TrySaveConfig(_config);
            UpdateProcessMonitorStateLocked();
        }

        return modified;
    }

    private static HashSet<string> NormalizeExeSet(IEnumerable<string> exes)
    {
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exe in exes)
        {
            var value = ExeNameNormalizer.Normalize(exe);
            if (!string.IsNullOrEmpty(value))
            {
                normalized.Add(value);
            }
        }

        return normalized;
    }

    private static List<PendingRouteReset> MergePendingRouteResets(
        IReadOnlyList<PendingRouteReset> liveResets,
        IReadOnlyList<PendingRouteReset> incomingResets)
    {
        var merged = new List<PendingRouteReset>(liveResets.Count + incomingResets.Count);
        var seen = new HashSet<(string Exe, AudioFlow Flow)>();

        foreach (var reset in liveResets)
        {
            var key = (ExeNameNormalizer.Normalize(reset.ExeName), reset.Flow);
            if (seen.Add(key))
            {
                merged.Add(reset with { });
            }
        }

        foreach (var reset in incomingResets)
        {
            var key = (ExeNameNormalizer.Normalize(reset.ExeName), reset.Flow);
            if (seen.Add(key))
            {
                merged.Add(reset with { });
            }
        }

        return merged;
    }

    private static bool AreProfilesAudioEquivalent(AudioProfile left, AudioProfile right)
    {
        return AreDeviceRoleTargetsEqual(left.DefaultRenderTarget, right.DefaultRenderTarget) &&
               AreDeviceRoleTargetsEqual(left.DefaultCaptureTarget, right.DefaultCaptureTarget) &&
               left.MasterRenderVolume == right.MasterRenderVolume &&
               left.MasterRenderMute == right.MasterRenderMute &&
               left.MasterCaptureVolume == right.MasterCaptureVolume &&
               left.MasterCaptureMute == right.MasterCaptureMute &&
               AreAppDeviceRoutesEqual(left.AppDeviceRoutes, right.AppDeviceRoutes) &&
               AreAppVolumeRulesEqual(left.AppVolumeRules, right.AppVolumeRules) &&
               left.WildcardDucking.Enabled == right.WildcardDucking.Enabled &&
               left.WildcardDucking.VolumePercent == right.WildcardDucking.VolumePercent &&
               left.WildcardDucking.Mute == right.WildcardDucking.Mute;
    }

    private static bool AreDeviceRoleTargetsEqual(DeviceRoleTarget left, DeviceRoleTarget right)
    {
        return left.Mode == right.Mode &&
               left.Scope == right.Scope &&
               AreFallbacksEqual(left.PrimaryDevices, right.PrimaryDevices) &&
               AreFallbacksEqual(left.CommunicationsDevices, right.CommunicationsDevices);
    }

    private static bool AreFallbacksEqual(
        IReadOnlyList<DeviceFallbackEntry> left,
        IReadOnlyList<DeviceFallbackEntry> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].DeviceId, right[i].DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreAppDeviceRoutesEqual(
        IReadOnlyList<AppDeviceRoute> left,
        IReadOnlyList<AppDeviceRoute> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!string.Equals(
                    ExeNameNormalizer.Normalize(a.ExeName),
                    ExeNameNormalizer.Normalize(b.ExeName),
                    StringComparison.Ordinal) ||
                a.ResetRenderToSystemDefault != b.ResetRenderToSystemDefault ||
                a.ResetCaptureToSystemDefault != b.ResetCaptureToSystemDefault ||
                !AreFallbacksEqual(a.RenderFallbackDevices, b.RenderFallbackDevices) ||
                !AreFallbacksEqual(a.CaptureFallbackDevices, b.CaptureFallbackDevices))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreAppVolumeRulesEqual(
        IReadOnlyList<AppVolumeRule> left,
        IReadOnlyList<AppVolumeRule> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!string.Equals(
                    ExeNameNormalizer.Normalize(a.ExeName),
                    ExeNameNormalizer.Normalize(b.ExeName),
                    StringComparison.Ordinal) ||
                a.VolumePercent != b.VolumePercent ||
                a.Mute != b.Mute)
            {
                return false;
            }
        }

        return true;
    }

    private static AppConfig CloneConfig(AppConfig source)
    {
        return new AppConfig(
            source.Profiles.Select(CloneProfile).ToList(),
            source.Rules.Select(CloneRule).ToList(),
            CloneSettings(source.Settings),
            source.PendingRouteResets.Select(r => r with { }).ToList());
    }

    private static AutomationRule CloneRule(AutomationRule source)
    {
        return new AutomationRule(
            source.Id,
            source.Name,
            source.Enabled,
            source.PriorityOrder,
            source.TargetExeName,
            source.TriggerMode,
            source.ProfileId);
    }

    private static AudioProfile CloneProfile(AudioProfile source)
    {
        return new AudioProfile
        {
            Id = source.Id,
            Name = source.Name,
            DefaultRenderTarget = CloneDeviceRoleTarget(source.DefaultRenderTarget),
            DefaultCaptureTarget = CloneDeviceRoleTarget(source.DefaultCaptureTarget),
            MasterRenderVolume = source.MasterRenderVolume,
            MasterRenderMute = source.MasterRenderMute,
            MasterCaptureVolume = source.MasterCaptureVolume,
            MasterCaptureMute = source.MasterCaptureMute,
            AppDeviceRoutes = source.AppDeviceRoutes.Select(r => new AppDeviceRoute
            {
                ExeName = r.ExeName,
                ResetRenderToSystemDefault = r.ResetRenderToSystemDefault,
                RenderFallbackDevices = r.RenderFallbackDevices.Select(d => d with { }).ToList(),
                ResetCaptureToSystemDefault = r.ResetCaptureToSystemDefault,
                CaptureFallbackDevices = r.CaptureFallbackDevices.Select(d => d with { }).ToList()
            }).ToList(),
            AppVolumeRules = source.AppVolumeRules.Select(v => new AppVolumeRule(
                v.ExeName,
                v.VolumePercent,
                v.Mute)).ToList(),
            WildcardDucking = new WildcardDuckingConfig(
                source.WildcardDucking.Enabled,
                source.WildcardDucking.VolumePercent,
                source.WildcardDucking.Mute)
        };
    }

    private static DeviceRoleTarget CloneDeviceRoleTarget(DeviceRoleTarget? source)
    {
        if (source is null)
        {
            return new DeviceRoleTarget();
        }

        return new DeviceRoleTarget(
            source.Mode,
            source.Scope,
            source.PrimaryDevices.Select(d => d with { }).ToList(),
            source.CommunicationsDevices.Select(d => d with { }).ToList());
    }

    private static AppSettings CloneSettings(AppSettings source)
    {
        return new AppSettings
        {
            RevertMode = source.RevertMode,
            DefaultProfileId = source.DefaultProfileId,
            ForegroundDebounceMs = source.ForegroundDebounceMs,
            ShowToastNotifications = source.ShowToastNotifications,
            StartWithWindows = source.StartWithWindows,
            MinimizeToTrayOnClose = source.MinimizeToTrayOnClose
        };
    }

    private void RaiseEvents(ProfileSwitchedEventArgs? switchedArgs, bool stateChanged)
    {
        if (switchedArgs is not null)
        {
            ProfileSwitched?.Invoke(this, switchedArgs);
        }

        if (stateChanged)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool NeedsProcessMonitor(AppConfig config)
    {
        return config.PendingRouteResets.Count > 0 ||
               config.Rules.Any(r => r.Enabled && r.TriggerMode == TriggerMode.ProcessRunning);
    }

    private static AudioProfile? FindProfile(AppConfig config, Guid? profileId)
    {
        if (profileId is not Guid id)
        {
            return null;
        }

        return config.Profiles.FirstOrDefault(p => p.Id == id);
    }

    private static string MapDeviceSlotKey(AudioFlow flow, AudioRole role)
    {
        if (flow == AudioFlow.Render)
        {
            return role == AudioRole.Communications
                ? AudioSlotKeys.RenderCommunications
                : AudioSlotKeys.RenderMultimedia;
        }

        return role == AudioRole.Communications
            ? AudioSlotKeys.CaptureCommunications
            : AudioSlotKeys.CaptureMultimedia;
    }

    private string? ResolveActiveOutputFriendlyName()
    {
        try
        {
            var defaultId = _audioBackend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Multimedia)
                            ?? _audioBackend.GetDefaultDeviceId(AudioFlow.Render, AudioRole.Console);
            if (string.IsNullOrEmpty(defaultId))
            {
                return null;
            }

            var devices = _audioBackend.GetDevices(AudioFlow.Render);
            var match = devices.FirstOrDefault(d => string.Equals(d.Id, defaultId, StringComparison.OrdinalIgnoreCase));
            return match?.FriendlyName;
        }
        catch (Exception ex)
        {
            _activityLog.Warn($"Failed to resolve active output device name: {ex.Message}");
            return null;
        }
    }

    private string? SafeGetCurrentForegroundExe()
    {
        try
        {
            return _foregroundMonitor.GetCurrentForegroundExe();
        }
        catch (Exception ex)
        {
            _activityLog.Warn($"Failed to query current foreground window: {ex.Message}");
            return null;
        }
    }

    private IEnumerable<string> SafeGetRunningExes()
    {
        try
        {
            return _processMonitor.GetRunningExes();
        }
        catch (Exception ex)
        {
            _activityLog.Warn($"Failed to query running processes: {ex.Message}");
            return [];
        }
    }

    private IReadOnlyList<AudioSessionInfo>? SafeGetAudioSessions()
    {
        try
        {
            return _audioBackend.GetAudioSessions();
        }
        catch (Exception ex)
        {
            _activityLog.Warn($"Failed to query active audio sessions: {ex.Message}");
            return null;
        }
    }

    private void TrySaveConfig(AppConfig config)
    {
        try
        {
            _configStore.Save(config);
        }
        catch (Exception ex)
        {
            _activityLog.Warn($"Failed to save configuration: {ex.Message}");
        }
    }
}
