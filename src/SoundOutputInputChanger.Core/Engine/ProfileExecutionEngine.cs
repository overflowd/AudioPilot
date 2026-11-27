using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Core.Engine;

public static class AudioSlotKeys
{
    public const string RenderMultimedia = "RenderMultimedia";
    public const string RenderCommunications = "RenderCommunications";
    public const string CaptureMultimedia = "CaptureMultimedia";
    public const string CaptureCommunications = "CaptureCommunications";
    public const string MasterRender = "MasterRender";
    public const string MasterCapture = "MasterCapture";
}

public sealed class ProfileExecutionEngine
{
    private static readonly AudioRole[] AllRoles =
    [
        AudioRole.Console,
        AudioRole.Multimedia,
        AudioRole.Communications
    ];

    private readonly IAudioBackend _audio;
    private readonly IActivityLog _log;

    private readonly Dictionary<string, (int VolumePercent, bool Mute)> _sessionBaselines = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ExeName, AudioFlow Flow), string?> _routeBaselines = new();
    private readonly HashSet<string> _snapshotTouchedSlots = new(StringComparer.Ordinal);
    private LiveAudioState? _preRuleSnapshot;

    public ProfileExecutionEngine(IAudioBackend audio, IActivityLog log)
    {
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public void ApplyTransition(
        TransitionKind kind,
        RuleDecision previous,
        RuleDecision next,
        AppConfig config,
        IReadOnlySet<string> userOverriddenSlots,
        IReadOnlySet<string> userOverriddenSessionKeys)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(userOverriddenSlots);
        ArgumentNullException.ThrowIfNull(userOverriddenSessionKeys);

        if (kind == TransitionKind.NoChange)
        {
            return;
        }

        switch (kind)
        {
            case TransitionKind.RuleActivated:
                if (previous.ProfileId is null)
                {
                    CapturePreRuleSnapshot();
                }

                ApplyTargetProfile(next, config, trackUnwindBaselines: true, trackSnapshotTouched: true);
                break;

            case TransitionKind.RuleSwitched:
            case TransitionKind.ManualLockApplied:
                if (previous.ProfileId is null)
                {
                    CapturePreRuleSnapshot();
                }
                else
                {
                    UnwindOutgoingAppState(config, userOverriddenSessionKeys);
                }

                ApplyTargetProfile(next, config, trackUnwindBaselines: true, trackSnapshotTouched: true);
                break;

            case TransitionKind.SharedProfileRuleSwitched:
                ReconcileSharedProfileExemptionDelta(previous, next, config, userOverriddenSessionKeys);
                break;

            case TransitionKind.RevertedToIdle:
                UnwindOutgoingAppState(config, userOverriddenSessionKeys);
                RevertToIdleState(config, userOverriddenSlots);
                break;
        }
    }

    public void ReapplyActiveProfile(
        RuleDecision currentDecision,
        AppConfig config,
        IReadOnlySet<string> userOverriddenSessionKeys)
    {
        ArgumentNullException.ThrowIfNull(currentDecision);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(userOverriddenSessionKeys);

        if (currentDecision.ProfileId is null)
        {
            return;
        }

        UnwindOutgoingAppState(config, userOverriddenSessionKeys);
        ApplyTargetProfile(currentDecision, config, trackUnwindBaselines: true, trackSnapshotTouched: true);
    }

    public void ApplyToLateStartingSession(
        AudioSessionInfo session,
        AudioProfile activeProfile,
        string? activeTriggerExe,
        IReadOnlySet<string> userOverriddenSessionKeys)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(activeProfile);
        ArgumentNullException.ThrowIfNull(userOverriddenSessionKeys);

        var normalizedExe = ExeNameNormalizer.Normalize(session.ExeName);
        if (string.IsNullOrEmpty(normalizedExe))
        {
            return;
        }

        if (session.ProcessId > 0)
        {
            var matchingRoute = activeProfile.AppDeviceRoutes
                .FirstOrDefault(r => ExeNameNormalizer.Normalize(r.ExeName) == normalizedExe);

            if (matchingRoute is not null)
            {
                IReadOnlyList<AudioDeviceInfo>? renderDevices = null;
                IReadOnlyList<AudioDeviceInfo>? captureDevices = null;

                if (matchingRoute.ResetRenderToSystemDefault || matchingRoute.RenderFallbackDevices.Count > 0)
                {
                    renderDevices ??= SafeGetDevices(AudioFlow.Render);
                    ApplyAppRouteForFlow(
                        normalizedExe,
                        AudioFlow.Render,
                        matchingRoute.ResetRenderToSystemDefault,
                        matchingRoute.RenderFallbackDevices,
                        renderDevices,
                        [session.ProcessId],
                        trackUnwindBaselines: true);
                }

                if (matchingRoute.ResetCaptureToSystemDefault || matchingRoute.CaptureFallbackDevices.Count > 0)
                {
                    captureDevices ??= SafeGetDevices(AudioFlow.Capture);
                    ApplyAppRouteForFlow(
                        normalizedExe,
                        AudioFlow.Capture,
                        matchingRoute.ResetCaptureToSystemDefault,
                        matchingRoute.CaptureFallbackDevices,
                        captureDevices,
                        [session.ProcessId],
                        trackUnwindBaselines: true);
                }
            }
        }

        if (session.Flow != AudioFlow.Render || userOverriddenSessionKeys.Contains(session.SessionInstanceId))
        {
            return;
        }

        var explicitRule = activeProfile.AppVolumeRules
            .LastOrDefault(r => ExeNameNormalizer.Normalize(r.ExeName) == normalizedExe);

        if (explicitRule is not null)
        {
            ApplyExplicitVolumeToSession(session, explicitRule, trackUnwindBaselines: true);
            return;
        }

        if (activeProfile.WildcardDucking.Enabled)
        {
            var normalizedTrigger = ExeNameNormalizer.Normalize(activeTriggerExe);
            if (string.IsNullOrEmpty(normalizedTrigger) || normalizedExe != normalizedTrigger)
            {
                ApplyWildcardToSession(session, activeProfile.WildcardDucking, trackUnwindBaselines: true);
            }
        }
    }

    public bool TryApplyPendingRouteResetsForSession(
        AudioSessionInfo session,
        AppConfig config,
        AudioProfile? activeProfile)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(config);

        if (session.ProcessId <= 0 || config.PendingRouteResets.Count == 0)
        {
            return false;
        }

        var normalizedExe = ExeNameNormalizer.Normalize(session.ExeName);
        if (string.IsNullOrEmpty(normalizedExe))
        {
            return false;
        }

        var modified = false;
        for (var i = config.PendingRouteResets.Count - 1; i >= 0; i--)
        {
            var pending = config.PendingRouteResets[i];
            if (ExeNameNormalizer.Normalize(pending.ExeName) != normalizedExe)
            {
                continue;
            }

            if (IsRoutedByProfile(activeProfile, normalizedExe, pending.Flow))
            {
                _routeBaselines.TryAdd((normalizedExe, pending.Flow), pending.RestoreDeviceId);
                config.PendingRouteResets.RemoveAt(i);
                modified = true;
                _log.Info($"Adopted pending {pending.Flow} route baseline for '{normalizedExe}' into active profile '{activeProfile!.Name}'.");
                continue;
            }

            if (TrySetAppDefaultEndpointAllRoles(session.ProcessId, pending.Flow, pending.RestoreDeviceId, normalizedExe))
            {
                config.PendingRouteResets.RemoveAt(i);
                modified = true;
                _log.Info($"Applied pending {pending.Flow} route reset for '{normalizedExe}' (PID {session.ProcessId}).");
            }
        }

        return modified;
    }

    public bool ApplyHotplugFallbackForActiveProfile(
        AudioProfile activeProfile,
        AudioFlow flow,
        IReadOnlySet<string> userOverriddenSlots)
    {
        ArgumentNullException.ThrowIfNull(activeProfile);
        ArgumentNullException.ThrowIfNull(userOverriddenSlots);

        var target = flow == AudioFlow.Render
            ? activeProfile.DefaultRenderTarget
            : activeProfile.DefaultCaptureTarget;

        if (target.Mode != DeviceTargetMode.SetDevice)
        {
            return false;
        }

        var devices = SafeGetDevices(flow);
        if (devices is null)
        {
            return false;
        }

        var multimediaSlot = flow == AudioFlow.Render ? AudioSlotKeys.RenderMultimedia : AudioSlotKeys.CaptureMultimedia;
        var commsSlot = flow == AudioFlow.Render ? AudioSlotKeys.RenderCommunications : AudioSlotKeys.CaptureCommunications;
        var switched = false;

        var handlesMultimedia = target.Scope is RoleScope.Both or RoleScope.MultimediaOnly or RoleScope.SeparatePerRole;
        if (handlesMultimedia && !userOverriddenSlots.Contains(multimediaSlot))
        {
            var best = ResolveBestActiveDevice(target.PrimaryDevices, devices);
            if (best is not null)
            {
                var currentMultimedia = SafeGetDefaultDeviceId(flow, AudioRole.Multimedia);
                var currentConsole = SafeGetDefaultDeviceId(flow, AudioRole.Console);
                if (!DeviceIdEquals(currentMultimedia, best.Id) || !DeviceIdEquals(currentConsole, best.Id))
                {
                    if (TrySetMultimediaDefaultDevice(best.Id, flow))
                    {
                        _snapshotTouchedSlots.Add(multimediaSlot);
                        switched = true;
                        _log.Info($"Hotplug switched {flow} Multimedia default to '{best.FriendlyName}' for profile '{activeProfile.Name}'.");
                    }
                }
            }
        }

        var handlesComms = target.Scope is RoleScope.Both or RoleScope.CommunicationsOnly or RoleScope.SeparatePerRole;
        if (handlesComms && !userOverriddenSlots.Contains(commsSlot))
        {
            var commsFallbacks = GetCommunicationsFallbackList(target);
            var best = ResolveBestActiveDevice(commsFallbacks, devices);
            if (best is not null)
            {
                var currentComms = SafeGetDefaultDeviceId(flow, AudioRole.Communications);
                if (!DeviceIdEquals(currentComms, best.Id))
                {
                    if (TrySetCommunicationsDefaultDevice(best.Id, flow))
                    {
                        _snapshotTouchedSlots.Add(commsSlot);
                        switched = true;
                        _log.Info($"Hotplug switched {flow} Communications default to '{best.FriendlyName}' for profile '{activeProfile.Name}'.");
                    }
                }
            }
        }

        return switched;
    }

    private void CapturePreRuleSnapshot()
    {
        _snapshotTouchedSlots.Clear();
        try
        {
            _preRuleSnapshot = _audio.CaptureLiveState();
        }
        catch (Exception ex)
        {
            _preRuleSnapshot = null;
            _log.Warn($"Failed to capture pre-rule audio snapshot: {ex.Message}");
        }
    }

    private void ApplyTargetProfile(
        RuleDecision next,
        AppConfig config,
        bool trackUnwindBaselines,
        bool trackSnapshotTouched)
    {
        var profile = config.Profiles.FirstOrDefault(p => p.Id == next.ProfileId);
        if (profile is null)
        {
            _log.Warn($"Target profile '{next.ProfileId}' was not found in configuration.");
            return;
        }

        ApplyProfile(
            profile,
            next.TriggerExeName,
            trackUnwindBaselines,
            trackSnapshotTouched,
            config.PendingRouteResets);

        var reason = next.IsManualLock
            ? "Manual lock"
            : string.IsNullOrWhiteSpace(next.TriggerExeName)
                ? "Rule match"
                : $"Trigger '{next.TriggerExeName}'";
        _log.Info($"Applied profile '{profile.Name}' ({reason}).");
    }

    private void ApplyProfile(
        AudioProfile profile,
        string? triggerExe,
        bool trackUnwindBaselines,
        bool trackSnapshotTouched,
        List<PendingRouteReset>? pendingRouteResets = null)
    {
        IReadOnlyList<AudioDeviceInfo>? renderDevices = null;
        IReadOnlyList<AudioDeviceInfo>? captureDevices = null;

        if (profile.DefaultRenderTarget.Mode == DeviceTargetMode.SetDevice)
        {
            renderDevices = SafeGetDevices(AudioFlow.Render);
            if (renderDevices is not null)
            {
                ApplyDefaultDeviceTarget(AudioFlow.Render, profile.DefaultRenderTarget, renderDevices, trackSnapshotTouched);
            }
        }

        if (profile.DefaultCaptureTarget.Mode == DeviceTargetMode.SetDevice)
        {
            captureDevices = SafeGetDevices(AudioFlow.Capture);
            if (captureDevices is not null)
            {
                ApplyDefaultDeviceTarget(AudioFlow.Capture, profile.DefaultCaptureTarget, captureDevices, trackSnapshotTouched);
            }
        }

        if (profile.MasterRenderVolume.HasValue || profile.MasterRenderMute.HasValue)
        {
            int? clamped = profile.MasterRenderVolume.HasValue
                ? Math.Clamp(profile.MasterRenderVolume.Value, 0, 100)
                : null;
            if (TrySetMasterVolume(AudioFlow.Render, clamped, profile.MasterRenderMute) && trackSnapshotTouched)
            {
                _snapshotTouchedSlots.Add(AudioSlotKeys.MasterRender);
            }
        }

        if (profile.MasterCaptureVolume.HasValue || profile.MasterCaptureMute.HasValue)
        {
            int? clamped = profile.MasterCaptureVolume.HasValue
                ? Math.Clamp(profile.MasterCaptureVolume.Value, 0, 100)
                : null;
            if (TrySetMasterVolume(AudioFlow.Capture, clamped, profile.MasterCaptureMute) && trackSnapshotTouched)
            {
                _snapshotTouchedSlots.Add(AudioSlotKeys.MasterCapture);
            }
        }

        var needsSessions = profile.AppDeviceRoutes.Count > 0 ||
                            profile.AppVolumeRules.Count > 0 ||
                            profile.WildcardDucking.Enabled;

        if (!needsSessions)
        {
            return;
        }

        var sessions = SafeGetAudioSessions();
        if (sessions is null)
        {
            return;
        }

        if (profile.AppDeviceRoutes.Count > 0)
        {
            ApplyAppDeviceRoutes(
                profile,
                sessions,
                ref renderDevices,
                ref captureDevices,
                trackUnwindBaselines,
                pendingRouteResets);
        }

        ApplySessionVolumesAndDucking(profile, triggerExe, sessions, trackUnwindBaselines);
    }

    private void ApplyDefaultDeviceTarget(
        AudioFlow flow,
        DeviceRoleTarget target,
        IReadOnlyList<AudioDeviceInfo> devices,
        bool trackSnapshotTouched)
    {
        var multimediaSlot = flow == AudioFlow.Render ? AudioSlotKeys.RenderMultimedia : AudioSlotKeys.CaptureMultimedia;
        var commsSlot = flow == AudioFlow.Render ? AudioSlotKeys.RenderCommunications : AudioSlotKeys.CaptureCommunications;

        switch (target.Scope)
        {
            case RoleScope.Both:
            {
                var best = ResolveBestActiveDevice(target.PrimaryDevices, devices);
                if (best is null)
                {
                    if (target.PrimaryDevices.Count > 0)
                    {
                        _log.Warn($"No active fallback device found for {flow} (Both roles).");
                    }

                    return;
                }

                if (TrySetMultimediaDefaultDevice(best.Id, flow) && trackSnapshotTouched)
                {
                    _snapshotTouchedSlots.Add(multimediaSlot);
                }

                if (TrySetCommunicationsDefaultDevice(best.Id, flow) && trackSnapshotTouched)
                {
                    _snapshotTouchedSlots.Add(commsSlot);
                }

                break;
            }

            case RoleScope.MultimediaOnly:
            {
                var best = ResolveBestActiveDevice(target.PrimaryDevices, devices);
                if (best is null)
                {
                    if (target.PrimaryDevices.Count > 0)
                    {
                        _log.Warn($"No active fallback device found for {flow} (Multimedia role).");
                    }

                    return;
                }

                if (TrySetMultimediaDefaultDevice(best.Id, flow) && trackSnapshotTouched)
                {
                    _snapshotTouchedSlots.Add(multimediaSlot);
                }

                break;
            }

            case RoleScope.CommunicationsOnly:
            {
                var fallbacks = GetCommunicationsFallbackList(target);
                var best = ResolveBestActiveDevice(fallbacks, devices);
                if (best is null)
                {
                    if (fallbacks.Count > 0)
                    {
                        _log.Warn($"No active fallback device found for {flow} (Communications role).");
                    }

                    return;
                }

                if (TrySetCommunicationsDefaultDevice(best.Id, flow) && trackSnapshotTouched)
                {
                    _snapshotTouchedSlots.Add(commsSlot);
                }

                break;
            }

            case RoleScope.SeparatePerRole:
            {
                var bestPrimary = ResolveBestActiveDevice(target.PrimaryDevices, devices);
                if (bestPrimary is not null)
                {
                    if (TrySetMultimediaDefaultDevice(bestPrimary.Id, flow) && trackSnapshotTouched)
                    {
                        _snapshotTouchedSlots.Add(multimediaSlot);
                    }
                }
                else if (target.PrimaryDevices.Count > 0)
                {
                    _log.Warn($"No active fallback device found for {flow} (Multimedia role).");
                }

                var bestComms = ResolveBestActiveDevice(target.CommunicationsDevices, devices);
                if (bestComms is not null)
                {
                    if (TrySetCommunicationsDefaultDevice(bestComms.Id, flow) && trackSnapshotTouched)
                    {
                        _snapshotTouchedSlots.Add(commsSlot);
                    }
                }
                else if (target.CommunicationsDevices.Count > 0)
                {
                    _log.Warn($"No active fallback device found for {flow} (Communications role).");
                }

                break;
            }
        }
    }

    private void ApplyAppDeviceRoutes(
        AudioProfile profile,
        IReadOnlyList<AudioSessionInfo> sessions,
        ref IReadOnlyList<AudioDeviceInfo>? renderDevices,
        ref IReadOnlyList<AudioDeviceInfo>? captureDevices,
        bool trackUnwindBaselines,
        List<PendingRouteReset>? pendingRouteResets = null)
    {
        foreach (var route in profile.AppDeviceRoutes)
        {
            var exe = ExeNameNormalizer.Normalize(route.ExeName);
            if (string.IsNullOrEmpty(exe))
            {
                continue;
            }

            var matchingPids = sessions
                .Where(s => s.ProcessId > 0 && ExeNameNormalizer.Normalize(s.ExeName) == exe)
                .Select(s => s.ProcessId)
                .Distinct()
                .ToList();

            if (matchingPids.Count == 0)
            {
                continue;
            }

            if (route.ResetRenderToSystemDefault || route.RenderFallbackDevices.Count > 0)
            {
                renderDevices ??= SafeGetDevices(AudioFlow.Render);
                ApplyAppRouteForFlow(
                    exe,
                    AudioFlow.Render,
                    route.ResetRenderToSystemDefault,
                    route.RenderFallbackDevices,
                    renderDevices,
                    matchingPids,
                    trackUnwindBaselines,
                    pendingRouteResets);
            }

            if (route.ResetCaptureToSystemDefault || route.CaptureFallbackDevices.Count > 0)
            {
                captureDevices ??= SafeGetDevices(AudioFlow.Capture);
                ApplyAppRouteForFlow(
                    exe,
                    AudioFlow.Capture,
                    route.ResetCaptureToSystemDefault,
                    route.CaptureFallbackDevices,
                    captureDevices,
                    matchingPids,
                    trackUnwindBaselines,
                    pendingRouteResets);
            }
        }
    }

    private void ApplyAppRouteForFlow(
        string normalizedExe,
        AudioFlow flow,
        bool resetToSystemDefault,
        IReadOnlyList<DeviceFallbackEntry> fallbackDevices,
        IReadOnlyList<AudioDeviceInfo>? availableDevices,
        IReadOnlyList<int> processIds,
        bool trackUnwindBaselines,
        List<PendingRouteReset>? pendingRouteResets = null)
    {
        string? targetDeviceId;
        if (resetToSystemDefault)
        {
            targetDeviceId = null;
        }
        else
        {
            if (availableDevices is null)
            {
                return;
            }

            var best = ResolveBestActiveDevice(fallbackDevices, availableDevices);
            if (best is null)
            {
                _log.Warn($"No active {flow} fallback device found for per-app route '{normalizedExe}'.");
                return;
            }

            targetDeviceId = best.Id;
        }

        string? originalEndpoint = null;
        var adoptedFromPending = false;
        var hasBaseline = _routeBaselines.ContainsKey((normalizedExe, flow));
        if (trackUnwindBaselines && !hasBaseline && processIds.Count > 0)
        {
            if (pendingRouteResets is not null)
            {
                var pendingIndex = pendingRouteResets.FindIndex(p =>
                    ExeNameNormalizer.Normalize(p.ExeName) == normalizedExe && p.Flow == flow);
                if (pendingIndex >= 0)
                {
                    originalEndpoint = pendingRouteResets[pendingIndex].RestoreDeviceId;
                    adoptedFromPending = true;
                }
            }

            if (!adoptedFromPending)
            {
                originalEndpoint = SafeGetAppDefaultEndpoint(processIds[0], flow);
            }
        }

        var anySucceeded = false;
        foreach (var pid in processIds)
        {
            if (TrySetAppDefaultEndpointAllRoles(pid, flow, targetDeviceId, normalizedExe))
            {
                anySucceeded = true;
            }
        }

        if (anySucceeded && trackUnwindBaselines)
        {
            if (!hasBaseline)
            {
                _routeBaselines[(normalizedExe, flow)] = originalEndpoint;
            }

            if (adoptedFromPending && pendingRouteResets is not null)
            {
                pendingRouteResets.RemoveAll(p =>
                    ExeNameNormalizer.Normalize(p.ExeName) == normalizedExe && p.Flow == flow);
            }
        }
    }

    private void ApplySessionVolumesAndDucking(
        AudioProfile profile,
        string? triggerExe,
        IReadOnlyList<AudioSessionInfo> sessions,
        bool trackUnwindBaselines)
    {
        var explicitRules = new Dictionary<string, AppVolumeRule>(StringComparer.Ordinal);
        foreach (var rule in profile.AppVolumeRules)
        {
            var exe = ExeNameNormalizer.Normalize(rule.ExeName);
            if (!string.IsNullOrEmpty(exe))
            {
                explicitRules[exe] = rule;
            }
        }

        var normalizedTrigger = ExeNameNormalizer.Normalize(triggerExe);

        foreach (var session in sessions)
        {
            if (session.Flow != AudioFlow.Render)
            {
                continue;
            }

            var exe = ExeNameNormalizer.Normalize(session.ExeName);
            if (string.IsNullOrEmpty(exe))
            {
                continue;
            }

            if (explicitRules.TryGetValue(exe, out var explicitRule))
            {
                ApplyExplicitVolumeToSession(session, explicitRule, trackUnwindBaselines);
                continue;
            }

            if (profile.WildcardDucking.Enabled)
            {
                if (!string.IsNullOrEmpty(normalizedTrigger) && exe == normalizedTrigger)
                {
                    continue;
                }

                ApplyWildcardToSession(session, profile.WildcardDucking, trackUnwindBaselines);
            }
        }
    }

    private void ApplyExplicitVolumeToSession(
        AudioSessionInfo session,
        AppVolumeRule rule,
        bool trackUnwindBaselines)
    {
        var targetVolume = Math.Clamp(rule.VolumePercent, 0, 100);
        var targetMute = rule.Mute;

        if (session.VolumePercent == targetVolume && session.Mute == targetMute)
        {
            return;
        }

        if (TrySetSessionVolume(session.SessionInstanceId, targetVolume, targetMute, session.ExeName) &&
            trackUnwindBaselines)
        {
            _sessionBaselines.TryAdd(session.SessionInstanceId, (session.VolumePercent, session.Mute));
        }
    }

    private void ApplyWildcardToSession(
        AudioSessionInfo session,
        WildcardDuckingConfig wildcard,
        bool trackUnwindBaselines)
    {
        var ceiling = Math.Clamp(wildcard.VolumePercent, 0, 100);
        var targetVolume = Math.Min(session.VolumePercent, ceiling);
        var targetMute = session.Mute || wildcard.Mute;

        if (targetVolume == session.VolumePercent && targetMute == session.Mute)
        {
            return;
        }

        if (TrySetSessionVolume(session.SessionInstanceId, targetVolume, targetMute, session.ExeName) &&
            trackUnwindBaselines)
        {
            _sessionBaselines.TryAdd(session.SessionInstanceId, (session.VolumePercent, session.Mute));
        }
    }

    private void ReconcileSharedProfileExemptionDelta(
        RuleDecision previous,
        RuleDecision next,
        AppConfig config,
        IReadOnlySet<string> userOverriddenSessionKeys)
    {
        var profile = config.Profiles.FirstOrDefault(p => p.Id == next.ProfileId);
        if (profile is null)
        {
            _log.Warn($"Shared profile '{next.ProfileId}' was not found in configuration.");
            return;
        }

        var outgoingTrigger = ExeNameNormalizer.Normalize(previous.TriggerExeName);
        var incomingTrigger = ExeNameNormalizer.Normalize(next.TriggerExeName);

        if (profile.WildcardDucking.Enabled && outgoingTrigger != incomingTrigger)
        {
            var explicitExes = new HashSet<string>(
                profile.AppVolumeRules
                    .Select(r => ExeNameNormalizer.Normalize(r.ExeName))
                    .Where(e => !string.IsNullOrEmpty(e)),
                StringComparer.Ordinal);

            var sessions = SafeGetAudioSessions();
            if (sessions is not null)
            {
                // Restore newly exempt incoming trigger exe to its pre-duck baseline
                if (!string.IsNullOrEmpty(incomingTrigger) && !explicitExes.Contains(incomingTrigger))
                {
                    foreach (var session in sessions)
                    {
                        if (session.Flow != AudioFlow.Render ||
                            ExeNameNormalizer.Normalize(session.ExeName) != incomingTrigger)
                        {
                            continue;
                        }

                        if (_sessionBaselines.TryGetValue(session.SessionInstanceId, out var baseline))
                        {
                            if (!userOverriddenSessionKeys.Contains(session.SessionInstanceId))
                            {
                                TrySetSessionVolume(
                                    session.SessionInstanceId,
                                    baseline.VolumePercent,
                                    baseline.Mute,
                                    session.ExeName);
                            }

                            _sessionBaselines.Remove(session.SessionInstanceId);
                        }
                    }
                }

                // Duck outgoing trigger exe now that it is no longer exempt
                if (!string.IsNullOrEmpty(outgoingTrigger) && !explicitExes.Contains(outgoingTrigger))
                {
                    foreach (var session in sessions)
                    {
                        if (session.Flow != AudioFlow.Render ||
                            ExeNameNormalizer.Normalize(session.ExeName) != outgoingTrigger)
                        {
                            continue;
                        }

                        if (!userOverriddenSessionKeys.Contains(session.SessionInstanceId))
                        {
                            ApplyWildcardToSession(session, profile.WildcardDucking, trackUnwindBaselines: true);
                        }
                    }
                }
            }
        }

        _log.Info($"Switched shared profile '{profile.Name}' trigger from '{outgoingTrigger}' to '{incomingTrigger}'.");
    }

    private void UnwindOutgoingAppState(AppConfig config, IReadOnlySet<string> userOverriddenSessionKeys)
    {
        if (_sessionBaselines.Count == 0 && _routeBaselines.Count == 0)
        {
            return;
        }

        var sessions = SafeGetAudioSessions() ?? [];
        var liveSessionIds = new HashSet<string>(
            sessions.Select(s => s.SessionInstanceId),
            StringComparer.Ordinal);

        foreach (var (sessionInstanceId, baseline) in _sessionBaselines)
        {
            if (userOverriddenSessionKeys.Contains(sessionInstanceId))
            {
                continue;
            }

            if (liveSessionIds.Contains(sessionInstanceId))
            {
                TrySetSessionVolume(sessionInstanceId, baseline.VolumePercent, baseline.Mute, sessionInstanceId);
            }
        }

        _sessionBaselines.Clear();

        foreach (var ((exeName, flow), restoreDeviceId) in _routeBaselines)
        {
            var matchingPids = sessions
                .Where(s => s.ProcessId > 0 && ExeNameNormalizer.Normalize(s.ExeName) == exeName)
                .Select(s => s.ProcessId)
                .Distinct()
                .ToList();

            var allSucceeded = matchingPids.Count > 0;
            foreach (var pid in matchingPids)
            {
                if (!TrySetAppDefaultEndpointAllRoles(pid, flow, restoreDeviceId, exeName))
                {
                    allSucceeded = false;
                }
            }

            if (!allSucceeded)
            {
                config.PendingRouteResets.RemoveAll(p =>
                    ExeNameNormalizer.Normalize(p.ExeName) == exeName && p.Flow == flow);
                config.PendingRouteResets.Add(new PendingRouteReset(exeName, flow, restoreDeviceId));
                _log.Info($"Queued pending {flow} route reset for '{exeName}'.");
            }
        }

        _routeBaselines.Clear();
    }

    private void RevertToIdleState(AppConfig config, IReadOnlySet<string> userOverriddenSlots)
    {
        if (config.Settings.RevertMode == RevertMode.DefaultProfile)
        {
            _preRuleSnapshot = null;
            _snapshotTouchedSlots.Clear();

            var defaultProfile = config.Profiles.FirstOrDefault(p => p.Id == config.Settings.DefaultProfileId);
            if (defaultProfile is null)
            {
                _log.Warn("Default profile not found; skipped revert profile application.");
                return;
            }

            ApplyProfile(defaultProfile, triggerExe: null, trackUnwindBaselines: false, trackSnapshotTouched: false);
            _log.Info($"Reverted to default profile '{defaultProfile.Name}'.");
            return;
        }

        if (_preRuleSnapshot is LiveAudioState snapshot)
        {
            if (_snapshotTouchedSlots.Contains(AudioSlotKeys.RenderMultimedia) &&
                !userOverriddenSlots.Contains(AudioSlotKeys.RenderMultimedia) &&
                snapshot.DefaultRenderMultimediaId is not null)
            {
                TrySetMultimediaDefaultDevice(snapshot.DefaultRenderMultimediaId, AudioFlow.Render);
            }

            if (_snapshotTouchedSlots.Contains(AudioSlotKeys.RenderCommunications) &&
                !userOverriddenSlots.Contains(AudioSlotKeys.RenderCommunications) &&
                snapshot.DefaultRenderCommunicationsId is not null)
            {
                TrySetCommunicationsDefaultDevice(snapshot.DefaultRenderCommunicationsId, AudioFlow.Render);
            }

            if (_snapshotTouchedSlots.Contains(AudioSlotKeys.CaptureMultimedia) &&
                !userOverriddenSlots.Contains(AudioSlotKeys.CaptureMultimedia) &&
                snapshot.DefaultCaptureMultimediaId is not null)
            {
                TrySetMultimediaDefaultDevice(snapshot.DefaultCaptureMultimediaId, AudioFlow.Capture);
            }

            if (_snapshotTouchedSlots.Contains(AudioSlotKeys.CaptureCommunications) &&
                !userOverriddenSlots.Contains(AudioSlotKeys.CaptureCommunications) &&
                snapshot.DefaultCaptureCommunicationsId is not null)
            {
                TrySetCommunicationsDefaultDevice(snapshot.DefaultCaptureCommunicationsId, AudioFlow.Capture);
            }

            if (_snapshotTouchedSlots.Contains(AudioSlotKeys.MasterRender) &&
                !userOverriddenSlots.Contains(AudioSlotKeys.MasterRender) &&
                (snapshot.MasterRenderVolume.HasValue || snapshot.MasterRenderMute.HasValue))
            {
                TrySetMasterVolume(AudioFlow.Render, snapshot.MasterRenderVolume, snapshot.MasterRenderMute);
            }

            if (_snapshotTouchedSlots.Contains(AudioSlotKeys.MasterCapture) &&
                !userOverriddenSlots.Contains(AudioSlotKeys.MasterCapture) &&
                (snapshot.MasterCaptureVolume.HasValue || snapshot.MasterCaptureMute.HasValue))
            {
                TrySetMasterVolume(AudioFlow.Capture, snapshot.MasterCaptureVolume, snapshot.MasterCaptureMute);
            }

            _log.Info("Reverted audio state to previous snapshot.");
        }

        _preRuleSnapshot = null;
        _snapshotTouchedSlots.Clear();
    }

    private static bool IsRoutedByProfile(AudioProfile? profile, string normalizedExe, AudioFlow flow)
    {
        if (profile is null)
        {
            return false;
        }

        foreach (var route in profile.AppDeviceRoutes)
        {
            if (ExeNameNormalizer.Normalize(route.ExeName) != normalizedExe)
            {
                continue;
            }

            if (flow == AudioFlow.Render &&
                (route.ResetRenderToSystemDefault || route.RenderFallbackDevices.Count > 0))
            {
                return true;
            }

            if (flow == AudioFlow.Capture &&
                (route.ResetCaptureToSystemDefault || route.CaptureFallbackDevices.Count > 0))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<DeviceFallbackEntry> GetCommunicationsFallbackList(DeviceRoleTarget target)
    {
        return target.Scope switch
        {
            RoleScope.Both => target.PrimaryDevices,
            RoleScope.SeparatePerRole => target.CommunicationsDevices,
            RoleScope.CommunicationsOnly => target.CommunicationsDevices.Count > 0
                ? target.CommunicationsDevices
                : target.PrimaryDevices,
            _ => []
        };
    }

    private static AudioDeviceInfo? ResolveBestActiveDevice(
        IReadOnlyList<DeviceFallbackEntry> fallbacks,
        IReadOnlyList<AudioDeviceInfo> devices)
    {
        foreach (var entry in fallbacks)
        {
            foreach (var device in devices)
            {
                if (device.IsActive && DeviceIdEquals(device.Id, entry.DeviceId))
                {
                    return device;
                }
            }
        }

        return null;
    }

    private static bool DeviceIdEquals(string? left, string? right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<AudioDeviceInfo>? SafeGetDevices(AudioFlow flow)
    {
        try
        {
            return _audio.GetDevices(flow);
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to enumerate {flow} audio devices: {ex.Message}");
            return null;
        }
    }

    private string? SafeGetDefaultDeviceId(AudioFlow flow, AudioRole role)
    {
        try
        {
            return _audio.GetDefaultDeviceId(flow, role);
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to read default {flow} ({role}) device: {ex.Message}");
            return null;
        }
    }

    private IReadOnlyList<AudioSessionInfo>? SafeGetAudioSessions()
    {
        try
        {
            return _audio.GetAudioSessions();
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to enumerate active audio sessions: {ex.Message}");
            return null;
        }
    }

    private string? SafeGetAppDefaultEndpoint(int processId, AudioFlow flow)
    {
        try
        {
            return _audio.GetAppDefaultEndpoint(processId, flow, AudioRole.Multimedia)
                   ?? _audio.GetAppDefaultEndpoint(processId, flow, AudioRole.Console);
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to query per-app {flow} endpoint for PID {processId}: {ex.Message}");
            return null;
        }
    }

    private bool TrySetMultimediaDefaultDevice(string deviceId, AudioFlow flow)
    {
        var succeeded = false;
        try
        {
            _audio.SetDefaultDevice(deviceId, AudioRole.Console);
            succeeded = true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to set default {flow} Console device '{deviceId}': {ex.Message}");
        }

        try
        {
            _audio.SetDefaultDevice(deviceId, AudioRole.Multimedia);
            succeeded = true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to set default {flow} Multimedia device '{deviceId}': {ex.Message}");
        }

        return succeeded;
    }

    private bool TrySetCommunicationsDefaultDevice(string deviceId, AudioFlow flow)
    {
        try
        {
            _audio.SetDefaultDevice(deviceId, AudioRole.Communications);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to set default {flow} Communications device '{deviceId}': {ex.Message}");
            return false;
        }
    }

    private bool TrySetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute)
    {
        try
        {
            _audio.SetMasterVolume(flow, volumePercent, mute);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to set master {flow} volume: {ex.Message}");
            return false;
        }
    }

    private bool TrySetSessionVolume(string sessionInstanceId, int? volumePercent, bool? mute, string label)
    {
        try
        {
            _audio.SetSessionVolume(sessionInstanceId, volumePercent, mute);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to set session volume for '{label}': {ex.Message}");
            return false;
        }
    }

    private bool TrySetAppDefaultEndpointAllRoles(int processId, AudioFlow flow, string? deviceId, string exeName)
    {
        try
        {
            foreach (var role in AllRoles)
            {
                _audio.SetAppDefaultEndpoint(processId, flow, role, deviceId);
            }

            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Failed to set per-app {flow} route for '{exeName}' (PID {processId}): {ex.Message}");
            return false;
        }
    }
}
