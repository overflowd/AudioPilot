# SoundOutputInputChanger Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a lightweight Windows 10/11 WPF tray utility and live audio mixer that automatically switches default output/input devices, routes per-app endpoints, and applies per-app and background-ducking volume profiles whenever configured `.exe` rules match.

**Architecture:** Clean 3-layer `.NET 9` solution (`Core` domain/rule/rollback engine with zero Win32 dependencies, `Audio` Windows Core Audio/WASAPI/COM/Win32 hook adapter, `App` Fluent-themed WPF desktop UI + system tray + Windows Toast notifications) plus an `xUnit` test project. All audio mutations are transition-driven, fault-isolated per action, stamped with a dedicated COM `EventContext` GUID to avoid fighting manual user edits, and paired with stateful per-session/per-route unwind baselines.

**Tech Stack:** C# / `.NET 9` (`net9.0` for `Core`, `net9.0-windows10.0.19041.0` for `Audio`, `App`, `Tests`), WPF with `.NET 9` native Fluent `ThemeMode="System"`, `CommunityToolkit.Mvvm`, `System.Windows.Forms.NotifyIcon` (via `UseWindowsForms=true`), `Microsoft.Toolkit.Uwp.Notifications`, hand-written Core Audio COM / WinRT interop (`IMMDeviceEnumerator`, `IAudioSessionManager2`, `IPolicyConfig`, `IAudioPolicyConfigFactory`), `xUnit`.

**Spec:** [docs/superpowers/specs/2026-11-27-sound-output-input-changer-design.md](../../specs/2026-11-27-sound-output-input-changer-design.md)

## Global Constraints

- Target OS: Windows 10 (1903+) and Windows 11 (verified on Windows 11 Build `26300` with `.NET 9 SDK 9.0.312`).
- All application UI copy, tray menus, toast notifications, activity log entries, documentation, and code comments must be in **English**.
- Runs under standard user privileges (no UAC elevation required); protected/elevated processes that deny query access are skipped cleanly.
- Persists configuration atomically at `%LocalAppData%\SoundOutputInputChanger\config.json` (temp file + atomic replace).
- Single-instance enforcement: launching a second instance focuses the existing main window instead of running two instances.
- Never call `ClearAllPersistedApplicationDefaultEndpoints()` (would wipe user's manual Windows Settings routes).
- Never overwrite manual device or volume changes made by the user while a rule remains active.
- No global keyboard hotkeys, DSP/APO drivers, or cloud sync in v1.

## Review Focus

1. **Corrupted or truncated `config.json` on startup:** Backup broken file to `config.json.corrupt.<timestamp>` and initialize clean defaults rather than crashing on launch *(pinned in Task 1)*.
2. **Multi-process apps (e.g., Chrome, Discord, Teams) sharing one `.exe` name across multiple PIDs/sessions:** `ActiveAudioSession` detection, `AppVolumeRules`, `WildcardDucking`, `AppDeviceRoutes`, and unwind rollback must handle all sessions sharing the normalized `.exe` name *(pinned in Task 2 & Task 3)*.
3. **Device hotplug vs. manual user override race:** Hardware unplug/arrival triggers fallback/upgrade only when the device slot was NOT manually overridden by the user mid-profile; external `OnDefaultDeviceChanged` marks the slot overridden *(pinned in Task 4)*.
4. **Partial COM failure on `IAudioPolicyConfigFactory` or disconnected device during profile apply:** Each profile action runs inside an isolated fault boundary, logging a warning to `IActivityLog` without aborting remaining device/volume actions *(pinned in Task 3 & Task 5)*.
5. **Mixed `.exe` casing or full file paths in rules/profiles (`"C:\App\Zoom.EXE"` vs `"zoom.exe"`):** All `.exe` identifiers normalize to lowercase filename-only (`zoom.exe`) across rules, exemptions, routes, and pending resets *(pinned in Task 1 & Task 2)*.

---

## File Structure Map

```
SoundOutputInputChanger.sln
src/
  SoundOutputInputChanger.Core/
    SoundOutputInputChanger.Core.csproj
    Models/
      AudioEnums.cs                 # AudioFlow, AudioRole, RoleScope, TriggerMode, RevertMode, DeviceTargetMode
      AudioProfile.cs               # AudioProfile, DeviceFallbackEntry, DeviceRoleTarget, AppDeviceRoute, AppVolumeRule, WildcardDuckingConfig
      AutomationRule.cs             # AutomationRule
      AppSettings.cs                # AppSettings, PendingRouteReset, AppConfig
      RuntimeSnapshots.cs           # AudioDeviceInfo, AudioSessionInfo, LiveAudioState, ActivityLogEntry
    Services/
      ExeNameNormalizer.cs          # Normalizes path/casing -> lowercase exe filename
      JsonConfigStore.cs            # Atomic JSON load/save + corrupt-file backup recovery
      IActivityLog.cs               # In-memory bounded activity log + change event
      IAudioBackend.cs              # Abstraction over Windows Core Audio / Policy / Routing + events
      ISystemMonitors.cs            # IForegroundWindowMonitor, IProcessMonitor, IDebounceTimer
    Engine/
      TriggerStateStore.cs          # Tracks running exes, foreground exe, active audio/mic sessions
      RuleEvaluator.cs              # Priority resolution + transition classification + pause/lock state
      ProfileExecutionEngine.cs     # Stateful apply, ceiling ducking, automatic unwind, snapshot restore, pending resets
      AutomationCoordinator.cs      # Wires monitors + IAudioBackend events + manual override tracking + hotplug recovery
  SoundOutputInputChanger.Audio/
    SoundOutputInputChanger.Audio.csproj
    Interop/
      CoreAudioGuids.cs             # Known CLSIDs, IIDs, DEVINTERFACE GUIDs, EngineEventContextGuid
      CoreAudioCom.cs               # IMMDeviceEnumerator, IMMDevice, IPropertyStore, IMMNotificationClient, IAudioEndpointVolume
      WasapiSessionCom.cs           # IAudioSessionManager2, IAudioSessionControl2, IAudioSessionNotification, IAudioSessionEvents, ISimpleAudioVolume
      PolicyConfigCom.cs            # IPolicyConfig + CPolicyConfigClient (system default switching)
      AudioPolicyConfigCom.cs       # IAudioPolicyConfigFactory WinRT activation + multi-IID probing (21H2/22H2+ & downlevel)
      Win32Native.cs                # SetWinEventHook, OpenProcess, QueryFullProcessImageName, EnumChildWindows, GetWindowThreadProcessId
    Services/
      ProcessMetadataResolver.cs    # PID/HWND -> exe name + UWP ApplicationFrameHost child resolution + icon path
      ForegroundWindowMonitor.cs    # EVENT_SYSTEM_FOREGROUND hook implementation
      LightweightProcessMonitor.cs  # On-demand low-CPU process diff monitor
      WindowsAudioBackend.cs        # IAudioBackend concrete implementation (WASAPI + PolicyConfig + AudioPolicyConfig)
  SoundOutputInputChanger.App/
    SoundOutputInputChanger.App.csproj
    App.xaml / App.xaml.cs          # Single-instance mutex/pipe, DI composition root, Fluent ThemeMode="System", lifecycle
    Services/
      SingleInstanceService.cs      # Mutex + NamedPipe activation listener
      StartupRegistryService.cs     # HKCU\...\Run registration
      ToastNotificationService.cs   # Windows Toast notifications with Tag/Group replacement
      TrayIconService.cs            # NotifyIcon + dynamic Auto/Lock/Pause/Open/Exit context menu
    ViewModels/
      MainWindowViewModel.cs        # Navigation, status header, pause/lock sync
      RulesViewModel.cs             # Drag-drop priority list, rule & profile CRUD, fallback device editing, sliders
      RunningAppPickerViewModel.cs  # Running windows/processes picker list
      LiveMixerViewModel.cs         # Live default selectors, live master/session sliders, Save Current State as Profile
      SettingsViewModel.cs          # Global settings + Activity Log display/clear
    Views/
      MainWindow.xaml / .cs
      RulesView.xaml / .cs
      RunningAppPickerDialog.xaml / .cs
      LiveMixerView.xaml / .cs
      SettingsView.xaml / .cs
tests/
  SoundOutputInputChanger.Tests/
    SoundOutputInputChanger.Tests.csproj
    Fakes/
      FakeAudioBackend.cs           # In-memory controllable IAudioBackend for deterministic engine & VM tests
      FakeDebounceTimer.cs          # Manual-trigger deterministic timer
    Core/
      ExeNameNormalizerTests.cs
      JsonConfigStoreTests.cs
      RuleEvaluatorTests.cs
      ProfileExecutionEngineTests.cs
      AutomationCoordinatorTests.cs
    Audio/
      CoreAudioInteropTests.cs
      ProcessMetadataResolverTests.cs
    App/
      ServicesAndViewModelsTests.cs
```

---

### Task 1: Solution Scaffolding, Domain Models & Atomic Config Persistence

**Files:**
- Create: `SoundOutputInputChanger.sln`
- Create: `src/SoundOutputInputChanger.Core/SoundOutputInputChanger.Core.csproj`
- Create: `src/SoundOutputInputChanger.Audio/SoundOutputInputChanger.Audio.csproj`
- Create: `src/SoundOutputInputChanger.App/SoundOutputInputChanger.App.csproj`
- Create: `tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj`
- Create: `src/SoundOutputInputChanger.Core/Models/AudioEnums.cs`
- Create: `src/SoundOutputInputChanger.Core/Models/AudioProfile.cs`
- Create: `src/SoundOutputInputChanger.Core/Models/AutomationRule.cs`
- Create: `src/SoundOutputInputChanger.Core/Models/AppSettings.cs`
- Create: `src/SoundOutputInputChanger.Core/Models/RuntimeSnapshots.cs`
- Create: `src/SoundOutputInputChanger.Core/Services/ExeNameNormalizer.cs`
- Create: `src/SoundOutputInputChanger.Core/Services/JsonConfigStore.cs`
- Create: `.gitignore`
- Test: `tests/SoundOutputInputChanger.Tests/Core/ExeNameNormalizerTests.cs`
- Test: `tests/SoundOutputInputChanger.Tests/Core/JsonConfigStoreTests.cs`

**Interfaces:**
- Consumes: None (foundation task).
- Produces:
  - `ExeNameNormalizer.Normalize(string? rawExeOrPath) -> string` (returns lowercase filename e.g. `"zoom.exe"`, or `string.Empty` if blank)
  - `AudioProfile`, `DeviceFallbackEntry(string DeviceId, string FriendlyName)`, `DeviceRoleTarget(DeviceTargetMode Mode, RoleScope Scope, List<DeviceFallbackEntry> PrimaryDevices, List<DeviceFallbackEntry> CommunicationsDevices)`, `AppDeviceRoute`, `AppVolumeRule`, `WildcardDuckingConfig`
  - `AutomationRule(Guid Id, string Name, bool Enabled, int PriorityOrder, string TargetExeName, TriggerMode TriggerMode, Guid ProfileId)`
  - `AppSettings` (`RevertMode` default `DefaultProfile`, `DefaultProfileId`, `ForegroundDebounceMs` default `400`, `ShowToastNotifications` default `true`, `StartWithWindows` default `false`, `MinimizeToTrayOnClose` default `true`)
  - `PendingRouteReset(string ExeName, AudioFlow Flow, string? RestoreDeviceId)`
  - `AppConfig(List<AudioProfile> Profiles, List<AutomationRule> Rules, AppSettings Settings, List<PendingRouteReset> PendingRouteResets)`
  - `AudioDeviceInfo`, `AudioSessionInfo`, `LiveAudioState`, `ActivityLogEntry`
  - `IConfigStore` (`Load() -> AppConfig`, `Save(AppConfig config)`) and `JsonConfigStore(string? configPath = null)` (defaults to `%LocalAppData%\SoundOutputInputChanger\config.json`).

- [ ] **Step 1: Initialize git repo, `.gitignore`, solution, and `.NET 9` projects**

Create `.gitignore` (standard `.NET` bin/obj/vs ignores), initialize git if `.git` does not exist, and scaffold `SoundOutputInputChanger.sln` with:
- `SoundOutputInputChanger.Core` (`net9.0`, `Nullable=enable`, `ImplicitUsings=enable`)
- `SoundOutputInputChanger.Audio` (`net9.0-windows10.0.19041.0`, references `Core`)
- `SoundOutputInputChanger.App` (`net9.0-windows10.0.19041.0`, `UseWPF=true`, `UseWindowsForms=true`, `OutputType=WinExe`, references `Core` & `Audio`, packages: `CommunityToolkit.Mvvm`, `Microsoft.Toolkit.Uwp.Notifications`)
- `SoundOutputInputChanger.Tests` (`net9.0-windows10.0.19041.0`, `UseWPF=true`, `xUnit`, `Microsoft.NET.Test.Sdk`, `xunit.runner.visualstudio`, references `Core`, `Audio`, `App`).

- [ ] **Step 2: Write failing tests for `ExeNameNormalizer` and `JsonConfigStore`**

In `tests/SoundOutputInputChanger.Tests/Core/ExeNameNormalizerTests.cs`:
```csharp
public class ExeNameNormalizerTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Zoom\bin\Zoom.EXE", "zoom.exe")]
    [InlineData("  SPOTIFY.exe  ", "spotify.exe")]
    [InlineData("teams", "teams.exe")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalize_ExtractsLowercaseExeFilename(string? input, string expected)
    {
        Assert.Equal(expected, ExeNameNormalizer.Normalize(input));
    }
}
```

In `tests/SoundOutputInputChanger.Tests/Core/JsonConfigStoreTests.cs`:
```csharp
public class JsonConfigStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "SOIC_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    [Fact]
    public void Load_WhenMissing_CreatesDefaultConfigWithDefaultProfile()
    {
        var store = new JsonConfigStore(Path.Combine(_tempDir, "config.json"));
        var cfg = store.Load();
        Assert.Single(cfg.Profiles);
        Assert.Equal(cfg.Profiles[0].Id, cfg.Settings.DefaultProfileId);
        Assert.Equal(RevertMode.DefaultProfile, cfg.Settings.RevertMode);
        Assert.Equal(400, cfg.Settings.ForegroundDebounceMs);
        Assert.True(cfg.Settings.ShowToastNotifications);
        Assert.True(cfg.Settings.MinimizeToTrayOnClose);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsProfilesRulesAndPendingResets()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var store = new JsonConfigStore(path);
        var cfg = store.Load();
        cfg.Rules.Add(new AutomationRule { Name = "Meeting", TargetExeName = @"C:\Apps\Zoom.EXE", TriggerMode = TriggerMode.ActiveAudioSession, ProfileId = cfg.Profiles[0].Id });
        cfg.PendingRouteResets.Add(new PendingRouteReset("spotify.exe", AudioFlow.Render, null));
        store.Save(cfg);

        var reloaded = store.Load();
        Assert.Single(reloaded.Rules);
        Assert.Equal("zoom.exe", reloaded.Rules[0].TargetExeName);
        Assert.Single(reloaded.PendingRouteResets);
    }

    [Fact]
    public void Load_WhenJsonCorrupted_BacksUpCorruptFileAndReturnsDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "{ invalid json truncated");
        var store = new JsonConfigStore(path);

        var cfg = store.Load();
        Assert.Single(cfg.Profiles);
        Assert.Single(Directory.GetFiles(_tempDir, "config.json.corrupt.*"));
    }
}
```

- [ ] **Step 3: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ExeNameNormalizerTests|FullyQualifiedName~JsonConfigStoreTests"`
Expected: FAIL (types not defined).

- [ ] **Step 4: Implement domain models, `ExeNameNormalizer`, and `JsonConfigStore`**

- Implement `AudioEnums.cs`, `AudioProfile.cs`, `AutomationRule.cs`, `AppSettings.cs`, `RuntimeSnapshots.cs` with exact property names/defaults from Interfaces above.
- Implement `ExeNameNormalizer.Normalize(string? rawExeOrPath)`: trim whitespace, extract filename via `Path.GetFileName`, lowercase invariant, append `.exe` if non-empty and lacking an extension.
- Implement `JsonConfigStore`: normalize `.exe` fields on save/load; write to `<path>.tmp` then atomically replace (`File.Replace` when target exists, `File.Move` otherwise); on `JsonException` or null deserialization, copy broken file to `config.json.corrupt.<yyyyMMddHHmmss>` and return fresh defaults with one `"Default"` profile linked to `Settings.DefaultProfileId`.

- [ ] **Step 5: Run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj`
Expected: PASS (all Task 1 tests green).

- [ ] **Step 6: Commit**

```bash
git add .gitignore SoundOutputInputChanger.sln src/ tests/
git commit -m "feat: scaffold .NET 9 solution, domain models, and atomic JSON config store"
```

---

### Task 2: Rule Priority Evaluator & Trigger State Aggregator (`Core`)

**Files:**
- Create: `src/SoundOutputInputChanger.Core/Services/ISystemMonitors.cs`
- Create: `src/SoundOutputInputChanger.Core/Engine/TriggerStateStore.cs`
- Create: `src/SoundOutputInputChanger.Core/Engine/RuleEvaluator.cs`
- Create: `tests/SoundOutputInputChanger.Tests/Fakes/FakeDebounceTimer.cs`
- Test: `tests/SoundOutputInputChanger.Tests/Core/RuleEvaluatorTests.cs`

**Interfaces:**
- Consumes: `AutomationRule`, `TriggerMode`, `ExeNameNormalizer` from Task 1.
- Produces:
  - `IDebounceTimer` (`Schedule(TimeSpan delay, Action callback)`, `Cancel()`)
  - `IForegroundWindowMonitor` (`event EventHandler<string?> ForegroundExeChanged`, `Start()`, `Stop()`, `string? GetCurrentForegroundExe()`)
  - `IProcessMonitor` (`event EventHandler<IReadOnlySet<string>> RunningExesChanged`, `Start()`, `Stop()`, `IReadOnlySet<string> GetRunningExes()`)
  - `TriggerStateStore`:
    - `UpdateRunningExes(IEnumerable<string> exeNames)`
    - `UpdateForegroundExe(string? exeName)`
    - `UpdateActiveAudioSessions(IEnumerable<string> activeRenderOrCaptureExes)`
    - `IsRuleMatched(AutomationRule rule) -> bool`
  - `RuleDecision(Guid? RuleId, Guid? ProfileId, string? TriggerExeName, TriggerMode? TriggerMode, bool IsManualLock, bool IsPaused)`
  - `TransitionKind` enum (`NoChange`, `RuleActivated`, `RuleSwitched`, `SharedProfileRuleSwitched`, `RevertedToIdle`, `ManualLockApplied`)
  - `RuleEvaluator`:
    - `Evaluate(IReadOnlyList<AutomationRule> rules, TriggerStateStore state, bool isPaused, Guid? manualLockedProfileId, RuleDecision currentDecision) -> (TransitionKind Kind, RuleDecision NextDecision)`

- [ ] **Step 1: Write failing tests in `tests/SoundOutputInputChanger.Tests/Core/RuleEvaluatorTests.cs`**

Include tests verifying:
- `Evaluate_HighestPriorityMatchingRuleWins`: Rule A (`PriorityOrder = 1`, `ProcessRunning`, `spotify.exe`) and Rule B (`PriorityOrder = 0`, `ActiveAudioSession`, `zoom.exe`) both match -> Rule B wins with `TransitionKind.RuleActivated`.
- `Evaluate_DisabledRuleIsSkipped`: Highest priority rule with `Enabled = false` is ignored.
- `Evaluate_MultiProcessAppAudioSession_MatchesAndStaysMatchedUntilLastSessionEnds`: Two `chrome.exe` sessions active -> removing one keeps `ActiveAudioSession` matched; removing both triggers `TransitionKind.RevertedToIdle`.
- `Evaluate_NormalizedCaseAndPathMatching`: Rule with `"C:\Zoom\Zoom.EXE"` matches foreground `"zoom.exe"`.
- `Evaluate_SharedProfileTransition_ClassifiesAsSharedProfileRuleSwitched`: Active Rule A (`zoom.exe`, `ProfileId = P1`) -> Rule B (`teams.exe`, `ProfileId = P1`) returns `TransitionKind.SharedProfileRuleSwitched`.
- `Evaluate_WhenPaused_ReturnsNoChange`: Even when matching rule changes, `isPaused = true` returns `(NoChange, currentDecision)`.
- `Evaluate_WhenManualLockActive_OverridesAutomaticRules`: `manualLockedProfileId = P2` locks to `P2` with `TransitionKind.ManualLockApplied` regardless of running apps; clearing lock returns to automatic evaluation.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~RuleEvaluatorTests"`
Expected: FAIL (types not defined).

- [ ] **Step 3: Implement `ISystemMonitors.cs`, `TriggerStateStore.cs`, and `RuleEvaluator.cs`**

- `TriggerStateStore` stores normalized `HashSet<string>` (`StringComparer.OrdinalIgnoreCase`) for running exes and active audio exes, plus normalized `string?` for foreground exe.
- `RuleEvaluator.Evaluate` sorts enabled rules by `PriorityOrder` ascending, selects first match, and compares `(RuleId, ProfileId, IsManualLock)` against `currentDecision` to emit the exact `TransitionKind` (specifically emitting `SharedProfileRuleSwitched` when `Next.RuleId != Current.RuleId` and `Next.ProfileId == Current.ProfileId` and `!Next.IsManualLock`).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~RuleEvaluatorTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.Core/ tests/SoundOutputInputChanger.Tests/
git commit -m "feat: add priority rule evaluator and trigger state aggregator"
```

---

### Task 3: Stateful Profile Applier, Ceiling Ducking, Unwind Rollback & Snapshot Engine (`Core`)

**Files:**
- Create: `src/SoundOutputInputChanger.Core/Services/IActivityLog.cs`
- Create: `src/SoundOutputInputChanger.Core/Services/IAudioBackend.cs`
- Create: `src/SoundOutputInputChanger.Core/Engine/ProfileExecutionEngine.cs`
- Create: `tests/SoundOutputInputChanger.Tests/Fakes/FakeAudioBackend.cs`
- Test: `tests/SoundOutputInputChanger.Tests/Core/ProfileExecutionEngineTests.cs`

**Interfaces:**
- Consumes: All Task 1 models (`AudioProfile`, `AppSettings`, `PendingRouteReset`, `AudioDeviceInfo`, `AudioSessionInfo`, `LiveAudioState`, `ActivityLogEntry`), `ExeNameNormalizer`, `RuleDecision`, `TransitionKind`.
- Produces:
  - `IActivityLog` (`IReadOnlyList<ActivityLogEntry> Entries`, `event EventHandler<ActivityLogEntry>? EntryAdded`, `void Info(string message)`, `void Warn(string message)`, `void Clear()`) + `InMemoryActivityLog(int maxEntries = 200)`
  - `IAudioBackend`:
    - `IReadOnlyList<AudioDeviceInfo> GetDevices(AudioFlow flow)`
    - `string? GetDefaultDeviceId(AudioFlow flow, AudioRole role)`
    - `void SetDefaultDevice(string deviceId, AudioRole role)`
    - `(int VolumePercent, bool Mute)? GetMasterVolume(AudioFlow flow)`
    - `void SetMasterVolume(AudioFlow flow, int? volumePercent, bool? mute)`
    - `IReadOnlyList<AudioSessionInfo> GetAudioSessions()`
    - `void SetSessionVolume(string sessionInstanceId, int? volumePercent, bool? mute)`
    - `string? GetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role)`
    - `void SetAppDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? deviceId)` (`null` resets to system default)
    - `LiveAudioState CaptureLiveState()`
    - Events: `event EventHandler<ExternalDeviceChangeEventArgs>? ExternalDefaultDeviceChanged`, `event EventHandler<DeviceTopologyEventArgs>? DeviceTopologyChanged`, `event EventHandler<AudioSessionInfo>? SessionCreated`, `event EventHandler<AudioSessionStateEventArgs>? SessionStateChanged`, `event EventHandler<ExternalSessionVolumeEventArgs>? ExternalSessionVolumeChanged`, `event EventHandler<ExternalMasterVolumeEventArgs>? ExternalMasterVolumeChanged`
  - `ProfileExecutionEngine`:
    - `ApplyTransition(TransitionKind kind, RuleDecision previous, RuleDecision next, AppConfig config, IReadOnlySet<string> userOverriddenSlots, IReadOnlySet<string> userOverriddenSessionKeys)`
    - `ApplyToLateStartingSession(AudioSessionInfo session, AudioProfile activeProfile, string? activeTriggerExe, IReadOnlySet<string> userOverriddenSessionKeys)`
    - `TryApplyPendingRouteResetsForSession(AudioSessionInfo session, AppConfig config, AudioProfile? activeProfile)`
    - `ApplyHotplugFallbackForActiveProfile(AudioProfile activeProfile, AudioFlow flow, IReadOnlySet<string> userOverriddenSlots)`

- [ ] **Step 1: Write failing tests in `tests/SoundOutputInputChanger.Tests/Core/ProfileExecutionEngineTests.cs`**

Create `FakeAudioBackend` (supports injecting COM exceptions on specific calls, multiple sessions per `.exe`, device active/disconnected state, and tracking call history) and write tests for:
- `ApplyProfile_SelectsFirstConnectedFallbackDeviceAndAppliesRoles`: Primary disconnected, secondary active -> selects secondary for Multimedia & Communications roles independently/together as configured.
- `WildcardDucking_UsesCeilingSemantics_NeverBoostsQuieterOrUnmutesMuted`: Target `20%, Mute = false`. Sessions: `spotify.exe` (`80%`, unmuted) -> lowered to `20%`; `browser.exe` (`10%`, unmuted) -> stays `10%`; `vlc.exe` (`60%`, muted) -> stays muted (`20%` cap or untouched volume, remains muted); trigger `zoom.exe` (`100%`) -> exempt, stays `100%`; explicit `AppVolumeRule` `discord.exe` (`90%`) -> set to `90%`, exempt from wildcard.
- `RevertToDefaultProfile_AutomaticallyUnwindsOutgoingAppVolumesAndRoutes` *(Spec 1A)*: Meeting profile ducks `spotify.exe` (`80% -> 20%`) and routes `spotify.exe` to Speakers. Reverting to `DefaultProfile` (which doesn't list `spotify.exe`) restores `spotify.exe` to `80%` and resets its route to `null` (system default), while skipping any session in `userOverriddenSessionKeys`.
- `ProfileAToProfileB_UnwindsProfileABeforeApplyingProfileB` *(Spec 1A)*: Leaving Meeting -> Gaming restores Meeting-ducked apps before Gaming applies its rules.
- `PreviousSnapshot_RestoresOnlyEngineTouchedFields_SkipsUnchangedAndManualOverrides`: Profile leaves Capture `Unchanged` and Master Volume `null`; user manually overrides Render device mid-profile -> reverting restores only untouched-by-user, modified-by-engine fields.
- `SharedProfileRuleSwitched_ReconcilesOnlyWildcardExemptionDelta`: `zoom.exe -> teams.exe` sharing Meeting profile does NOT re-apply default devices; un-ducks `teams.exe` to its baseline and ducks `zoom.exe` down to `20%`.
- `LateStartingSession_AppliesExplicitVolumeOrWildcardAndPerAppRoute`: New `spotify.exe` session created mid-profile gets its explicit volume rule and per-app route automatically and records pre-duck baseline.
- `ExitedRoutedApp_QueuesPendingResetAndResetsOnNextLaunch`: Routed `spotify.exe` exits before revert -> adds `PendingRouteReset("spotify.exe", Render, null)` instead of calling any global reset; when `spotify.exe` later spawns while no profile routes it, `TryApplyPendingRouteResetsForSession` resets its route to `null` and removes the pending entry.
- `PartialComFailure_LogsWarningAndContinuesRemainingProfileActions` *(Review Focus #4)*: `FakeAudioBackend` throws `COMException` on `SetAppDefaultEndpoint` -> warning logged in `IActivityLog`, default device switch and `WildcardDucking` still execute cleanly.
- `MultiProcessApp_AppliesAndUnwindsAcrossAllMatchingSessions` *(Review Focus #2)*: Two `chrome.exe` sessions (`pid=101`, `pid=102`) both get ducked and both get unwound on revert.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ProfileExecutionEngineTests"`
Expected: FAIL (types not defined).

- [ ] **Step 3: Implement `IActivityLog.cs`, `IAudioBackend.cs`, and `ProfileExecutionEngine.cs`**

Key algorithmic details pinned by spec:
- Unwind baseline tracks `Dictionary<string, (int Volume, bool Mute)>` keyed by `SessionInstanceId` (recording original values the first time the engine modifies a session) and `Dictionary<(string ExeName, AudioFlow Flow), string?>` for modified per-app routes (storing previous endpoint ID or `null`).
- `PreviousSnapshot` captures initial `LiveAudioState` only on transition out of `Idle` and tracks a set of engine-touched slot keys (`RenderMultimedia`, `RenderCommunications`, `CaptureMultimedia`, `CaptureCommunications`, `MasterRender`, `MasterCapture`) across chained transitions (`Idle -> A -> B -> Idle`).
- Wrap each sub-operation (render default, capture default, master render, master capture, each per-app route, each per-app volume, each wildcard session) in `try/catch (Exception ex)` -> `_log.Warn(...)` so no single failure aborts the rest of the profile.
- Every profile switch emits an English summary entry to `IActivityLog`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ProfileExecutionEngineTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.Core/ tests/SoundOutputInputChanger.Tests/
git commit -m "feat: implement stateful profile execution engine with ceiling ducking and unwind rollback"
```

---

### Task 4: Manual Edit Protection, Hotplug Recovery & Automation Coordinator (`Core`)

**Files:**
- Create: `src/SoundOutputInputChanger.Core/Engine/AutomationCoordinator.cs`
- Test: `tests/SoundOutputInputChanger.Tests/Core/AutomationCoordinatorTests.cs`

**Interfaces:**
- Consumes: `IConfigStore`, `IActivityLog`, `IAudioBackend`, `IForegroundWindowMonitor`, `IProcessMonitor`, `IDebounceTimer`, `TriggerStateStore`, `RuleEvaluator`, `ProfileExecutionEngine`.
- Produces:
  - `ProfileSwitchedEventArgs(string ProfileName, string Reason, string? TriggerExeName, string? ActiveOutputFriendlyName)`
  - `AutomationCoordinator : IDisposable`:
    - `AppConfig Config { get; }`
    - `RuleDecision CurrentDecision { get; }`
    - `bool IsPaused { get; }`
    - `Guid? ManualLockedProfileId { get; }`
    - `event EventHandler<ProfileSwitchedEventArgs>? ProfileSwitched`
    - `event EventHandler? StateChanged`
    - `void Start()` (evaluates immediately; stays `Idle` if no rule matches)
    - `void Stop()` (detaches monitors, saves pending resets, does NOT force-revert audio)
    - `void SetPaused(bool paused)`
    - `void SetManualLock(Guid? profileId)` (`null` returns to Auto)
    - `void ReloadConfig(AppConfig updatedConfig)` (saves atomically, toggles `IProcessMonitor` on/off depending on whether any enabled `ProcessRunning` rule or pending route reset exists, re-evaluates)

- [ ] **Step 1: Write failing tests in `tests/SoundOutputInputChanger.Tests/Core/AutomationCoordinatorTests.cs`**

Write tests verifying:
- `Start_WhenNoRuleMatches_RemainsIdleAndDoesNotApplyDefaultProfile`: Boot state untouched (`SetDefaultDevice` call count == 0).
- `Start_WhenRuleMatches_AppliesProfileImmediatelyAndRaisesProfileSwitched`: Active `zoom.exe` session on startup switches to Meeting and fires `ProfileSwitched`.
- `ForegroundDebounce_CancelsRapidAltTabFlicker`: Focus shifts `notepad.exe -> game.exe -> notepad.exe` within `400 ms` -> `FakeDebounceTimer` never fires for `game.exe`, zero device switches.
- `ExternalUserVolumeOrDeviceEdit_IsNeverOverwrittenAndBlocksHotplugOnThatSlot` *(Review Focus #3)*: Active Meeting profile picks fallback Speakers (Headset disconnected). User manually switches default render device to Monitor (`ExternalDefaultDeviceChanged` fires). Then Headset reconnects (`DeviceTopologyChanged` fires) -> Coordinator does NOT override user's Monitor choice.
- `Hotplug_WhenPrimaryConnectsMidProfile_AndNotManuallyOverridden_UpgradesToPrimary` *(Spec 3A)*: Meeting profile fell back to Speakers; Headset becomes active -> automatically switches to Headset and logs hotplug upgrade.
- `Hotplug_WhenActiveFallbackDisconnects_DropsToNextFallback` *(Spec 3A)*: Active Headset disconnects -> switches to Speakers.
- `Stop_OnExit_LeavesAudioStateIntactAndPersistsPendingResets`: Calling `Stop()` while Meeting is active performs zero revert calls on `IAudioBackend` and persists config.
- `ReloadConfig_StartsProcessMonitorOnlyWhenNeeded`: No `ProcessRunning` rules & no pending resets -> `IProcessMonitor.Start()` not called; adding a `ProcessRunning` rule starts it.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~AutomationCoordinatorTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `AutomationCoordinator.cs`**

- Serialize all coordinator callbacks under a single lock (`object _sync`) to prevent races between `SetWinEventHook`, WASAPI callbacks, debounce timer, and UI commands.
- Maintain `HashSet<string> _userOverriddenSlots` and `HashSet<string> _userOverriddenSessions`, cleared whenever `RuleDecision` changes to a different rule/profile (kept on `SharedProfileRuleSwitched`).
- On `ForegroundExeChanged`, schedule `_debounceTimer.Schedule(TimeSpan.FromMilliseconds(Config.Settings.ForegroundDebounceMs), ...)`.
- On `SessionCreated`, update `TriggerStateStore`, run `TryApplyPendingRouteResetsForSession`, re-evaluate rules, and if still on the same active profile, run `ApplyToLateStartingSession`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~AutomationCoordinatorTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.Core/Engine/AutomationCoordinator.cs tests/SoundOutputInputChanger.Tests/Core/AutomationCoordinatorTests.cs
git commit -m "feat: add automation coordinator with manual edit protection and hotplug recovery"
```

---

### Task 5: Windows Core Audio, `IPolicyConfig` & `IAudioPolicyConfigFactory` COM Interop (`Audio`)

**Files:**
- Create: `src/SoundOutputInputChanger.Audio/Interop/CoreAudioGuids.cs`
- Create: `src/SoundOutputInputChanger.Audio/Interop/CoreAudioCom.cs`
- Create: `src/SoundOutputInputChanger.Audio/Interop/WasapiSessionCom.cs`
- Create: `src/SoundOutputInputChanger.Audio/Interop/PolicyConfigCom.cs`
- Create: `src/SoundOutputInputChanger.Audio/Interop/AudioPolicyConfigCom.cs`
- Test: `tests/SoundOutputInputChanger.Tests/Audio/CoreAudioInteropTests.cs`

**Interfaces:**
- Consumes: `AudioFlow`, `AudioRole` from Task 1.
- Produces:
  - `CoreAudioGuids.EngineEventContext` (`static readonly Guid` constant for stamping every engine audio write)
  - `CoreAudioGuids.DevInterfaceAudioRender` (`{e6327cad-dcec-4949-ae8a-991e976a79d2}`) and `DevInterfaceAudioCapture` (`{2eef81be-33fa-4800-9670-1cd474972c3f}`)
  - `PolicyConfigClient` (`SetDefaultEndpoint(string deviceId, AudioRole role)`) wrapping `IPolicyConfig` (`f8679f50-850a-41cf-9c72-430f290290c8`) / `CPolicyConfigClient` (`870af99c-171d-4f9e-af0d-e63df40c2bc9`)
  - `AudioPolicyConfigClient` (`bool IsAvailable`, `string? ActiveVariantName`, `string? GetPersistedDefaultEndpoint(int processId, AudioFlow flow, AudioRole role)`, `void SetPersistedDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? endpointId)`, `static string FormatDeviceInterfacePath(string endpointId, AudioFlow flow)`, `static string? ExtractEndpointIdFromDeviceInterfacePath(string? rawPath)`)
  - Full WASAPI COM interfaces with explicit `Guid eventContext` parameter on `ISimpleAudioVolume.SetMasterVolume`, `ISimpleAudioVolume.SetMute`, `IAudioEndpointVolume.SetMasterVolumeLevelScalar`, `IAudioEndpointVolume.SetMute`.

- [ ] **Step 1: Write failing tests in `tests/SoundOutputInputChanger.Tests/Audio/CoreAudioInteropTests.cs`**

Include unit & read-only host smoke tests:
- `FormatAndExtractDeviceInterfacePath_RoundTripsRenderAndCapture`:
  - Render `"{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}"` formats to `\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}#{e6327cad-dcec-4949-ae8a-991e976a79d2}` and extracts back identically.
  - Capture uses `#{2eef81be-33fa-4800-9670-1cd474972c3f}` and extracts back identically.
  - `null` / empty returns `null`.
- `MMDeviceEnumerator_ReadOnlySmoke_ActivatesAndEnumeratesWithoutThrowing`: Creates `MMDeviceEnumerator` COM object on Windows host and reads active render endpoints without modifying system state.
- `AudioPolicyConfigClient_ReadOnlySmoke_ProbesWin11FactoryWithoutCrashing`: Constructs `AudioPolicyConfigClient` and reads `GetPersistedDefaultEndpoint(Environment.ProcessId, AudioFlow.Render, AudioRole.Console)` without throwing (verifies WinRT activation + IID probing on Windows 11 Build `26300`).

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~CoreAudioInteropTests"`
Expected: FAIL.

- [ ] **Step 3: Implement COM interop files in `src/SoundOutputInputChanger.Audio/Interop/`**

- `AudioPolicyConfigCom.cs`:
  - P/Invoke `combase.dll`: `RoGetActivationFactory`, `WindowsCreateString`, `WindowsDeleteString`, `WindowsGetStringRawBuffer`.
  - Activates runtime class `"Windows.Media.Internal.AudioPolicyConfig"`.
  - Probes `IAudioPolicyConfigFactoryVariantFor21H2` (`ab3d4648-e242-459f-b02f-541c70306324`, `InterfaceIsIInspectable`, 19 placeholder methods before `SetPersistedDefaultAudioEndpoint` at vtable slot 26 and `GetPersistedDefaultAudioEndpoint` at slot 27) first, then falls back to `IAudioPolicyConfigFactoryVariantForDownlevel` (`2a59116d-6c4f-45e0-a74f-707e3fef9258`).
  - Does NOT expose or call `ClearAllPersistedApplicationDefaultEndpoints()`.
  - Passing `endpointId == null` passes `IntPtr.Zero` HSTRING to reset that PID to System Default.
- Ensure every COM call checks `HRESULT` via `[PreserveSig]` and releases temporary COM/HSTRING handles cleanly (`Marshal.ReleaseComObject` / `WindowsDeleteString`).

- [ ] **Step 4: Run tests to verify they pass on Windows 11 Build 26300**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~CoreAudioInteropTests"`
Expected: PASS (verifying real COM/WinRT activation on this machine!).

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.Audio/Interop/ tests/SoundOutputInputChanger.Tests/Audio/CoreAudioInteropTests.cs
git commit -m "feat: add Windows Core Audio, IPolicyConfig, and IAudioPolicyConfigFactory COM interop"
```

---

### Task 6: `WindowsAudioBackend`, Foreground Hook, UWP Resolver & Process Monitor (`Audio`)

**Files:**
- Create: `src/SoundOutputInputChanger.Audio/Interop/Win32Native.cs`
- Create: `src/SoundOutputInputChanger.Audio/Services/ProcessMetadataResolver.cs`
- Create: `src/SoundOutputInputChanger.Audio/Services/ForegroundWindowMonitor.cs`
- Create: `src/SoundOutputInputChanger.Audio/Services/LightweightProcessMonitor.cs`
- Create: `src/SoundOutputInputChanger.Audio/Services/WindowsAudioBackend.cs`
- Test: `tests/SoundOutputInputChanger.Tests/Audio/ProcessMetadataResolverTests.cs`

**Interfaces:**
- Consumes: `IAudioBackend`, `IForegroundWindowMonitor`, `IProcessMonitor`, `IActivityLog`, `ExeNameNormalizer`, Task 5 COM interop types.
- Produces:
  - `ProcessMetadata(int ProcessId, string ExeName, string? FullPath, string DisplayName)`
  - `ProcessMetadataResolver`:
    - `ResolveFromProcessId(int pid) -> ProcessMetadata?` (uses `PROCESS_QUERY_LIMITED_INFORMATION`, skips inaccessible processes without throwing)
    - `ResolveFromWindowHandle(nint hwnd) -> ProcessMetadata?` (when owner is `applicationframehost.exe`, enumerates child windows via `EnumChildWindows` to resolve the real UWP child PID/exe)
    - `GetRunningVisibleApps() -> IReadOnlyList<ProcessMetadata>` (deduplicated by `ExeName`, used by UI running-app picker)
  - `ForegroundWindowMonitor : IForegroundWindowMonitor, IDisposable` (`SetWinEventHook` `EVENT_SYSTEM_FOREGROUND`, `WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS`)
  - `LightweightProcessMonitor : IProcessMonitor, IDisposable` (1200 ms `PeriodicTimer` emitting only when normalized running-exe set actually changes)
  - `WindowsAudioBackend : IAudioBackend, IDisposable` (tracks all active render+capture devices & sessions, filters `EventContext == CoreAudioGuids.EngineEventContext` so self-writes never raise `External*` events, re-subscribes session notifications when devices are added/removed).

- [ ] **Step 1: Write failing tests in `tests/SoundOutputInputChanger.Tests/Audio/ProcessMetadataResolverTests.cs`**

Write tests verifying:
- `ResolveFromProcessId_ForCurrentProcess_ReturnsNormalizedExeAndPath`: Resolves `Environment.ProcessId` -> non-empty lowercase `.exe` name and existing `FullPath`.
- `ResolveFromProcessId_ForInvalidOrSystemPid_ReturnsNullWithoutThrowing`: `pid = 0`, `pid = 4`, `pid = int.MaxValue` -> returns `null`, no exception.
- `WindowsAudioBackend_ReadOnlySmoke_CapturesLiveStateAndDisposesCleanly`: Instantiates `WindowsAudioBackend`, calls `CaptureLiveState()`, verifies non-null lists and clean `Dispose()` with zero exceptions.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ProcessMetadataResolverTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `Win32Native.cs`, `ProcessMetadataResolver.cs`, `ForegroundWindowMonitor.cs`, `LightweightProcessMonitor.cs`, and `WindowsAudioBackend.cs`**

- In `WindowsAudioBackend`:
  - Subscribe `IMMNotificationClient` to `IMMDeviceEnumerator`.
  - For every `DEVICE_STATE_ACTIVE` Render and Capture endpoint, register `IAudioSessionNotification` on `IAudioSessionManager2` and `IAudioSessionEvents` on each live `IAudioSessionControl2`, plus `IAudioEndpointVolumeCallback` on the current default Render and Capture endpoints.
  - On `SetDefaultDevice(deviceId, role)`, mark an atomic short-lived self-write suppression entry (`(flow, role, deviceId, expiryUtc)` ~500 ms) because `IMMNotificationClient.OnDefaultDeviceChanged` does not carry an `EventContext` GUID; external changes for any other device/role fire `ExternalDefaultDeviceChanged`.
  - On `SetMasterVolume` and `SetSessionVolume`, pass `CoreAudioGuids.EngineEventContext`; inside `OnNotify` / `OnSimpleVolumeChanged`, ignore callbacks where `eventContext == CoreAudioGuids.EngineEventContext` and raise `ExternalMasterVolumeChanged` / `ExternalSessionVolumeChanged` otherwise.
  - Handle `ProcessId == 0` (System Sounds session) gracefully by exposing `ExeName = "system"` and never attempting per-app PID routing for PID 0.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ProcessMetadataResolverTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.Audio/ tests/SoundOutputInputChanger.Tests/Audio/ProcessMetadataResolverTests.cs
git commit -m "feat: implement WindowsAudioBackend, UWP process resolver, and event-driven monitors"
```

---

### Task 7: WPF Fluent App Shell, Single-Instance, System Tray, Startup & Toast Notifications (`App`)

**Files:**
- Create: `src/SoundOutputInputChanger.App/Services/SingleInstanceService.cs`
- Create: `src/SoundOutputInputChanger.App/Services/StartupRegistryService.cs`
- Create: `src/SoundOutputInputChanger.App/Services/ToastNotificationService.cs`
- Create: `src/SoundOutputInputChanger.App/Services/TrayIconService.cs`
- Create: `src/SoundOutputInputChanger.App/Services/WpfDebounceTimer.cs`
- Create: `src/SoundOutputInputChanger.App/ViewModels/MainWindowViewModel.cs`
- Create: `src/SoundOutputInputChanger.App/Views/MainWindow.xaml`
- Create: `src/SoundOutputInputChanger.App/Views/MainWindow.xaml.cs`
- Modify: `src/SoundOutputInputChanger.App/App.xaml`
- Modify: `src/SoundOutputInputChanger.App/App.xaml.cs`
- Test: `tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs`

**Interfaces:**
- Consumes: `AutomationCoordinator`, `IConfigStore`, `IActivityLog`, `IAudioBackend`, `ForegroundWindowMonitor`, `LightweightProcessMonitor`, `ProcessMetadataResolver`.
- Produces:
  - `IStartupService` (`bool IsEnabled()`, `void SetEnabled(bool enabled)`) implemented by `StartupRegistryService` (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value name `"SoundOutputInputChanger"`)
  - `INotificationService` (`void ShowProfileSwitched(ProfileSwitchedEventArgs args)`) implemented by `ToastNotificationService` (uses `ToastContentBuilder` with `.Show(t => { t.Tag = "profile-switch"; t.Group = "soic"; })`; swallows notification errors safely if Windows notifications are disabled)
  - `MainWindowViewModel` (`SelectedNavIndex`, `StatusBadgeText`, `IsPaused`, `TogglePauseCommand`, `NavigateCommand`, child view-model properties populated in Tasks 8–9)
  - `TrayIconService : IDisposable` (rebuilds profile switcher submenu whenever config/state changes; tooltip `"SoundOutputInputChanger — <Status>"`; double-click opens/activates main window).

- [ ] **Step 1: Write failing tests in `tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs`**

Write tests verifying:
- `MainWindowViewModel_StatusBadge_ReflectsAutoLockedAndPausedStates`:
  - Idle -> `"Auto: Idle"`
  - Active rule with profile `"Meeting"` -> `"Auto: Meeting"`
  - Manual lock `"Gaming"` -> `"Locked: Gaming"`
  - Paused -> `"Paused"`
- `ToastNotificationService_FormatsEnglishCopy`: Static/pure helper `FormatToastText(ProfileSwitchedEventArgs)` returns `("Profile Switched: Meeting", "Trigger: zoom.exe • Output: Headset")`.
- `StartupRegistryService_FormatsQuotedExecutableCommand`: `FormatRunValue(@"C:\Apps\SOIC\SoundOutputInputChanger.exe")` returns `"\"C:\\Apps\\SOIC\\SoundOutputInputChanger.exe\" --minimized"`.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ServicesAndViewModelsTests"`
Expected: FAIL.

- [ ] **Step 3: Implement shell services, `MainWindowViewModel`, `MainWindow.xaml`, and `App.xaml(.cs)`**

- In `App.xaml`: set `ThemeMode="System"` so WPF uses `.NET 9` native Windows 11 Fluent Light/Dark styling automatically.
- In `App.xaml.cs`:
  - Enforce single-instance via `SingleInstanceService` (named `Mutex` `"Local\\SoundOutputInputChanger_SingleInstance"` + named pipe `"SoundOutputInputChanger_Activate"`). If second instance, signal existing instance and `Shutdown(0)`.
  - Support `--minimized` launch argument (starts directly in system tray without popping main window on Windows login).
  - Intercept `MainWindow.Closing`: if `Config.Settings.MinimizeToTrayOnClose` and not explicit exit, cancel close and `Hide()` to tray.
  - Wire `AutomationCoordinator.ProfileSwitched` -> `ToastNotificationService.ShowProfileSwitched` when `Config.Settings.ShowToastNotifications` is `true`.
- In `MainWindow.xaml`: clean 2-column Fluent layout with left navigation (`Rules & Profiles`, `Live Mixer`, `Settings & Log`), top status pill + Pause/Resume toggle button, and content presenter. All labels in English.

- [ ] **Step 4: Build & run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~ServicesAndViewModelsTests"`
Expected: PASS and `SoundOutputInputChanger.App` builds cleanly.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.App/ tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs
git commit -m "feat: build Fluent WPF app shell, system tray, single-instance, and toast notifications"
```

---

### Task 8: Rules & Profiles Editor UI (`App`)

**Files:**
- Create: `src/SoundOutputInputChanger.App/ViewModels/RunningAppPickerViewModel.cs`
- Create: `src/SoundOutputInputChanger.App/ViewModels/RulesViewModel.cs`
- Create: `src/SoundOutputInputChanger.App/Views/RunningAppPickerDialog.xaml`
- Create: `src/SoundOutputInputChanger.App/Views/RunningAppPickerDialog.xaml.cs`
- Create: `src/SoundOutputInputChanger.App/Views/RulesView.xaml`
- Create: `src/SoundOutputInputChanger.App/Views/RulesView.xaml.cs`
- Modify: `src/SoundOutputInputChanger.App/ViewModels/MainWindowViewModel.cs`
- Modify: `src/SoundOutputInputChanger.App/Views/MainWindow.xaml`
- Modify: `tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs`

**Interfaces:**
- Consumes: `AutomationCoordinator`, `IAudioBackend`, `ProcessMetadataResolver`, Task 1 models.
- Produces:
  - `RulesViewModel`:
    - `ObservableCollection<AutomationRule> Rules` (ordered by `PriorityOrder`)
    - `ObservableCollection<AudioProfile> Profiles`
    - `AutomationRule? SelectedRule`, `AudioProfile? SelectedProfile`
    - Commands: `AddRuleCommand`, `DeleteRuleCommand`, `MoveRule(int oldIndex, int newIndex)`, `AddProfileCommand`, `DeleteProfileCommand` (blocks deleting `DefaultProfileId`), `AddFallbackDeviceCommand`, `RemoveFallbackDeviceCommand`, `AddAppRouteCommand`, `RemoveAppRouteCommand`, `AddAppVolumeRuleCommand`, `RemoveAppVolumeRuleCommand`, `SaveChangesCommand`
  - `RunningAppPickerDialog` returning selected normalized `ExeName` (from live visible apps or `.exe` OpenFileDialog).

- [ ] **Step 1: Add failing `RulesViewModel` tests to `tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs`**

Write tests verifying:
- `RulesViewModel_MoveRule_ReindexesPriorityOrderAndPersists`: Moving index `2 -> 0` updates `PriorityOrder` sequentially `0, 1, 2` and calls `ReloadConfig`.
- `RulesViewModel_DeleteDefaultProfile_IsBlocked`: Attempting to delete the profile referenced by `Settings.DefaultProfileId` leaves it intact.
- `RulesViewModel_AddAndSaveRule_NormalizesExeNameAndPersistsWildcardSlider`: Adding rule for `"C:\Tools\Discord.EXE"` with `WildcardDucking` (`Enabled = true, VolumePercent = 25, Mute = false`) persists normalized `"discord.exe"` and exact `25`.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~RulesViewModel"`
Expected: FAIL.

- [ ] **Step 3: Implement `RulesViewModel`, `RunningAppPickerViewModel`, `RulesView.xaml(.cs)`, and `RunningAppPickerDialog.xaml(.cs)`**

- Implement drag-and-drop reordering on the rule `ListBox` (plus Up/Down accessibility buttons) calling `RulesViewModel.MoveRule(oldIndex, newIndex)`.
- Profile editor controls (all English labels):
  - Profile selector (create/rename/delete/share across rules).
  - Target `.exe` textbox + `"Pick Running App..."` button + `"Browse .exe..."` button.
  - 3 radio buttons / ComboBox for Trigger Mode: `Process Running`, `Foreground Window`, `Active Audio / Mic`.
  - Default Output & Default Input sections: `Unchanged` vs `Set Device`, Role Scope (`Both (Multimedia & Communications)`, `Multimedia Only`, `Communications Only`, `Separate per Role`), ordered fallback device list (pick from active/known devices, reorder/remove).
  - Optional Master Output & Master Input checkboxes + 0–100% sliders + Mute toggle.
  - Per-App Device Routing list: `.exe`, Output target (fallback list or `Reset to System Default`), Input target.
  - Per-App Volume Rules list: `.exe`, Windows-style 0–100% slider with numeric `%` readout, Mute toggle.
  - Wildcard `"All Other Apps"` Ducking: Enable toggle, 0–100% absolute ceiling slider with `%` readout, Mute toggle, and brief caption `"Lowers louder apps to this ceiling; never boosts quieter apps or unmutes muted apps."`.
- Wire `RulesView` into `MainWindow.xaml` Tab 0.

- [ ] **Step 4: Build & run tests to verify they pass**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.App/ tests/SoundOutputInputChanger.Tests/
git commit -m "feat: build Rules & Profiles editor with drag-and-drop priority and running-app picker"
```

---

### Task 9: Live Mixer, "Save Current State as Profile", Settings & Activity Log UI + End-to-End Verification (`App`)

**Files:**
- Create: `src/SoundOutputInputChanger.App/ViewModels/LiveMixerViewModel.cs`
- Create: `src/SoundOutputInputChanger.App/ViewModels/SettingsViewModel.cs`
- Create: `src/SoundOutputInputChanger.App/Views/LiveMixerView.xaml`
- Create: `src/SoundOutputInputChanger.App/Views/LiveMixerView.xaml.cs`
- Create: `src/SoundOutputInputChanger.App/Views/SettingsView.xaml`
- Create: `src/SoundOutputInputChanger.App/Views/SettingsView.xaml.cs`
- Modify: `src/SoundOutputInputChanger.App/ViewModels/MainWindowViewModel.cs`
- Modify: `src/SoundOutputInputChanger.App/Views/MainWindow.xaml`
- Modify: `src/SoundOutputInputChanger.App/App.xaml.cs`
- Modify: `tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs`

**Interfaces:**
- Consumes: `AutomationCoordinator`, `IAudioBackend`, `IActivityLog`, `IStartupService`, `RulesViewModel`.
- Produces:
  - `LiveMixerViewModel`:
    - `ObservableCollection<AudioDeviceInfo> RenderDevices`, `CaptureDevices`
    - `string? SelectedDefaultRenderId`, `SelectedDefaultCaptureId`
    - `int MasterRenderVolume`, `bool MasterRenderMute`, `int MasterCaptureVolume`, `bool MasterCaptureMute`
    - `ObservableCollection<LiveSessionItemViewModel> ActiveSessions` (each exposes `ExeName`, `DisplayName`, `VolumePercent` 0–100, `Mute`, `AssignedRenderDeviceId`, `AssignedCaptureDeviceId`, two-way bound to `IAudioBackend`)
    - `SaveCurrentStateAsProfile(string profileName) -> AudioProfile` (captures default render/capture devices, master volumes, non-default per-app routes, and all active session volumes into a new `AudioProfile`, persists via `AutomationCoordinator.ReloadConfig`, and refreshes `RulesViewModel.Profiles`)
  - `SettingsViewModel`:
    - Binds `RevertMode`, `DefaultProfileId`, `ForegroundDebounceMs`, `StartWithWindows` (syncs with `IStartupService`), `MinimizeToTrayOnClose`, `ShowToastNotifications`
    - `ObservableCollection<ActivityLogEntry> LogEntries` + `ClearLogCommand`.

- [ ] **Step 1: Add failing `LiveMixerViewModel` and `SettingsViewModel` tests to `tests/SoundOutputInputChanger.Tests/App/ServicesAndViewModelsTests.cs`**

Write tests verifying:
- `LiveMixerViewModel_SaveCurrentStateAsProfile_CapturesDevicesRoutesAndVolumes`: With `FakeAudioBackend` having Headset default output, Mic default input, Master Render `75%`, `spotify.exe` at `40%` routed to Speakers -> `SaveCurrentStateAsProfile("Work")` adds profile `"Work"` containing exact Headset/Mic fallbacks, Master Render `75`, `AppDeviceRoute("spotify.exe" -> Speakers)`, and `AppVolumeRule("spotify.exe", 40, false)`.
- `LiveMixerViewModel_SliderChange_CallsAudioBackendSetSessionVolume`: Setting `VolumePercent = 30` on a live session item calls `FakeAudioBackend.SetSessionVolume(id, 30, null)`.
- `SettingsViewModel_ToggleStartWithWindows_UpdatesRegistryServiceAndPersistsConfig`: Toggling `StartWithWindows = true` calls `IStartupService.SetEnabled(true)` and saves `config.json`.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/SoundOutputInputChanger.Tests/SoundOutputInputChanger.Tests.csproj --filter "FullyQualifiedName~LiveMixerViewModel|FullyQualifiedName~SettingsViewModel"`
Expected: FAIL.

- [ ] **Step 3: Implement `LiveMixerViewModel`, `SettingsViewModel`, `LiveMixerView.xaml(.cs)`, and `SettingsView.xaml(.cs)`, and wire into `MainWindow`**

- Marshal `IAudioBackend` and `IActivityLog` events onto the WPF UI `Dispatcher` safely (with a suppression flag during backend-driven slider refreshes so UI bindings never echo writes back into `IAudioBackend`).
- In `LiveMixerView.xaml`: clean Windows Volume Mixer-style cards with top `"Save Current State as Profile"` button (inline name prompt), default output/input dropdowns + master sliders, and per-app session rows with 0–100% sliders, mute toggle buttons, and per-app output/input device dropdowns.
- In `SettingsView.xaml`: clean grouped Fluent settings cards + scrollable monospace/tabular Activity Log list with timestamps (`HH:mm:ss`) and `"Clear Log"` button.

- [ ] **Step 4: Run full test suite and Release build verification**

Run: `dotnet test SoundOutputInputChanger.sln --verbosity normal && dotnet build SoundOutputInputChanger.sln -c Release`
Expected: All tests PASS with 0 failures and Release build succeeds with 0 errors.

- [ ] **Step 5: Commit**

```bash
git add src/SoundOutputInputChanger.App/ tests/SoundOutputInputChanger.Tests/
git commit -m "feat: add Live Mixer with profile capture, Settings, and Activity Log views"
```
