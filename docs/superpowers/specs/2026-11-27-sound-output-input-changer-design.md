# SoundOutputInputChanger — Design Specification

**Date:** 2026-11-27
**Status:** Ready for Approval

## 1. Intent & Why

Windows users switching between daily tasks (meetings, gaming, media playback, audio production, etc.) constantly have to change their default output/input audio devices and rebalance background application volumes manually.

**SoundOutputInputChanger** is a lightweight, general-purpose Windows tray utility and live audio mixer that automatically switches system default output/input devices, routes specific apps to target devices, and applies per-app and background-ducking volume profiles whenever any configured `.exe` is running, focused, or actively using audio/microphone.

## 2. Goals, Non-Goals & Anti-Goals

### Goals
- Support automation rules for any `.exe` using three selectable trigger modes:
  1. **Process Running** (`ProcessRunning`) — matches while the executable is running.
  2. **Foreground Window** (`ForegroundWindow`) — matches while the executable owns the active foreground window (with configurable debounce).
  3. **Active Audio/Mic Session** (`ActiveAudioSession`) — matches while the executable has an active WASAPI render or capture session (`AudioSessionStateActive`).
- Deterministic priority-ordered rule engine (drag-and-drop ordering). When no rule matches, revert cleanly to either a user-defined **Default Profile** or the pre-rule **Previous Snapshot**.
- Comprehensive per-profile audio control:
  - System default output (render) and input (capture) device switching, supporting **Multimedia/Console** and **Communications** roles independently or together, plus `Unchanged`.
  - Optional master output/input volume (0–100%) and mute.
  - Per-app output/input device routing (`IAudioPolicyConfigFactory`, Windows 10/11).
  - Per-app WASAPI volume (0–100% Windows-style sliders) and mute.
  - Wildcard **"All other apps"** ducking (0–100% absolute ceiling slider and mute).
- Modern Windows 11 Fluent-styled WPF desktop UI (all UI, notifications, logs, and documentation in **English**):
  - System tray integration with quick profile locking, pause/resume, and status display.
  - Rules & Profiles editor with drag-and-drop priority and running-app picker.
  - Live Mixer with real-time sliders, per-app device routing controls, and one-click **"Save Current State as Profile"**.
  - Settings, Activity Log, optional Windows Toast notifications on profile switch, and Start with Windows.

### Non-Goals (v1)
- Global keyboard hotkeys.
- Audio DSP, equalizers, noise suppression, or virtual audio drivers (APO/VAC).
- Non-Windows operating systems.
- Cloud sync or user accounts.
- Requiring Administrator (UAC) elevation.

### Anti-Goals (Failure Conditions Even If Technically Functional)
- **Fighting the user:** Overwriting manual device or volume changes made by the user in Windows while a rule remains active.
- **Focus flickering:** Rapidly toggling audio devices during quick Alt+Tab switching.
- **Background bloat:** High idle CPU from aggressive polling or heavy Electron/WebView memory footprint for a 24/7 tray utility.
- **Fragile partial failures:** Aborting volume adjustments or crashing the app because a target Bluetooth/USB device is disconnected or a Windows build variant rejects an undocumented COM routing interface.
- **Destructive global resets:** Calling `ClearAllPersistedApplicationDefaultEndpoints()` and wiping per-app audio routes the user configured manually in Windows Settings.

## 3. Technical Constraints & Environment

- **Target OS:** Windows 10 (1903+) and Windows 11. Development environment: Windows 11 Build `26300`, `.NET 9 SDK 9.0.312`.
- **Language:** All application UI copy, tray menus, toast notifications, activity logs, documentation, and descriptions must be written in **English**.
- **Core Audio / COM Layer:**
  - WASAPI enumeration, endpoint volume, session monitoring, and per-app volume (`IMMDeviceEnumerator`, `IMMNotificationClient`, `IAudioEndpointVolume`, `IAudioSessionManager2`, `IAudioSessionNotification`, `IAudioSessionEvents`, `ISimpleAudioVolume`) use documented Windows Core Audio APIs.
  - System default device switching (`IPolicyConfig` / `IPolicyConfigVista`) and per-app endpoint routing (`IAudioPolicyConfigFactory`) rely on undocumented COM/WinRT interfaces. They must be isolated behind clean interfaces with multi-IID probing across Windows 10 and Windows 11 (22H2 / 24H2 / 25H2+ / 26300) and graceful fallback (log warning, continue remaining profile actions).
  - Self-write tracking uses a dedicated COM `EventContext` GUID so the engine reliably distinguishes its own audio writes from external user edits.
- **Permissions & Process Resolution:** Runs under standard user privileges. Process paths/names are queried via `PROCESS_QUERY_LIMITED_INFORMATION`. Microsoft Store / UWP apps hosted inside `ApplicationFrameHost.exe` are resolved to their underlying child process `.exe` name. Protected or elevated processes that deny access are skipped cleanly without throwing.
- **Single Instance:** Launching a second instance activates and focuses the existing window rather than spawning a duplicate process.
- **Persistence:** Configuration (rules, profiles, settings, and pending route-reset metadata) is stored locally at `%LocalAppData%\SoundOutputInputChanger\config.json` using atomic file replacement (write temp file + replace).

## 4. Approaches Considered

| Approach | Pros | Cons | Decision |
|---|---|---|---|
| **1. C# / .NET 9 + WPF (Fluent Theme)** | `.NET 9 SDK` already installed; mature Windows Core Audio/COM interop ecosystem (proven by EarTrumpet/SoundSwitch); low RAM/CPU for 24/7 tray residency; clean unpackaged deployment without MSIX friction; strong data-binding for drag-and-drop lists and live sliders. | Requires a Fluent theme library or .NET 9 WPF Fluent styling for native Windows 11 polish. | **Selected** |
| **2. C# / .NET 9 + WinUI 3 (Windows App SDK)** | Native Windows 11 Mica/WinUI look out of the box. | Weak built-in system tray support; heavier WindowsAppSDK/MSIX packaging and build friction. | Rejected |
| **3. Hybrid: C# / .NET 9 Audio Service + Web UI (WebView2 / Electron)** | High UI/CSS flexibility. | Two-process + IPC complexity; unnecessary memory overhead for an always-on tray app. | Rejected |

*(Pure Rust/C++ approaches were excluded because neither Rust nor MSVC toolchains are installed on the target machine.)*

## 5. Functional Design & Decisions

### 5.1. Data Model

#### Audio Profile (`AudioProfile`)
- `Id`, `Name`
- **System Default Output (`DefaultRenderTarget`):**
  - `Mode`: `Unchanged` | `SetDevice`
  - Role configuration supporting Multimedia/Console and Communications together (`Both`) or independently (`MultimediaOnly`, `CommunicationsOnly`, or distinct device lists per role).
  - Each device target stores an **ordered fallback list** of `(DeviceId, LastKnownFriendlyName)`.
- **System Default Input (`DefaultCaptureTarget`):** Same structure as output.
- **Optional Master Volumes:** `MasterRenderVolume` (`int?` 0–100), `MasterRenderMute` (`bool?`), `MasterCaptureVolume` (`int?` 0–100), `MasterCaptureMute` (`bool?`). `null` means leave untouched.
- **Per-App Device Routing (`AppDeviceRoutes[]`):**
  - `ExeName` (case-insensitive), optional `RenderFallbackDevices[]` (or explicit "Reset to System Default"), optional `CaptureFallbackDevices[]` (or "Reset to System Default").
- **Per-App Volume Rules (`AppVolumeRules[]`):**
  - `ExeName` (case-insensitive), `VolumePercent` (0–100 integer slider), `Mute` (`bool`).
- **Wildcard Ducking (`WildcardDucking`):**
  - `Enabled` (`bool`), `VolumePercent` (0–100 integer **absolute ceiling**), `Mute` (`bool`).
  - **Ceiling Semantics (User Decision — 2A):** Only lowers sessions whose current volume exceeds `VolumePercent` (`min(current, target)`). Never boosts apps that are already quieter than `VolumePercent`, and never unmutes apps that are already muted (`currentMute || targetMute`).
  - **Auto-Exemptions:** The rule's triggering `.exe` and any `.exe` explicitly listed in the same profile's `AppVolumeRules` are automatically exempt from `WildcardDucking`.

#### Automation Rule (`AutomationRule`)
- `Id`, `Name`, `Enabled` (`bool`), `PriorityOrder` (`int`, lower = higher priority)
- `TargetExeName` (case-insensitive, e.g., `teams.exe`)
- `TriggerMode`: `ProcessRunning` | `ForegroundWindow` | `ActiveAudioSession`
- `ProfileId`: Target `AudioProfile` (multiple rules may share one profile).

#### Global Settings (`AppSettings`)
- `RevertMode`: `DefaultProfile` (default) | `PreviousSnapshot`
- `DefaultProfileId`: Profile applied when reverting in `DefaultProfile` mode.
- `ForegroundDebounceMs`: Default `400`.
- `ShowToastNotifications`: Default `true`.
- `StartWithWindows`: Default `false` (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
- `MinimizeToTrayOnClose`: Default `true`.

### 5.2. Rule Engine & Stateful Rollback Semantics

1. **Event-Driven Monitoring:**
   - **Foreground Window:** `SetWinEventHook` (`EVENT_SYSTEM_FOREGROUND`) feeding a debounce timer (`ForegroundDebounceMs`).
   - **Active Audio/Mic Sessions:** WASAPI `IAudioSessionNotification.OnSessionCreated` and `IAudioSessionEvents.OnStateChanged` / `OnSessionDisconnected` across active render and capture endpoints, refreshed on topology changes via `IMMNotificationClient`.
   - **Process Running:** Lightweight process tracker active only when at least one enabled rule uses `ProcessRunning` (or when checking pending lazy route resets).
2. **Priority Resolution & Overrides:**
   - If automation is **Paused**, the engine takes no automated action.
   - If the user selected a **Manual Profile Lock** from the tray, that profile remains active until switched back to **Auto**.
   - Otherwise, enabled rules are evaluated in ascending `PriorityOrder`; the first matching rule wins.
3. **Stateful Unwind / Rollback on Transitions (User Decision — 1A):**
   - The engine maintains a lightweight baseline of app-level volumes (`AppVolumeRules` and `WildcardDucking`) and per-app routes (`AppDeviceRoutes`) that it actually modified while the outgoing profile was active.
   - When leaving Profile A (either reverting to `DefaultProfile` or switching to Profile B), the engine first **automatically unwinds** Profile A's app-level changes (restoring pre-ducked/pre-adjusted session volumes/mutes and reverting/resetting routed apps), skipping any session/slot the user manually edited mid-profile, and then applies the incoming profile.
   - This guarantees background apps are never left permanently stuck at ducked volumes when reverting in `DefaultProfile` mode.
4. **Respecting Manual User Edits:**
   - While the same rule/profile remains active, the engine never re-applies devices or volumes over manual changes.
   - Using COM `EventContext` GUID filtering on `IAudioEndpointVolumeCallback`, `IAudioSessionEvents.OnSimpleVolumeChanged`, and `IMMNotificationClient.OnDefaultDeviceChanged`, the engine detects external user edits and marks the corresponding device slot or app session as **user-overridden** for the duration of the active profile.
5. **Late-Starting Apps (`OnSessionCreated`):**
   - When a new audio session appears while a profile is active:
     - Apply matching `AppVolumeRule` or `WildcardDucking` (subject to exemptions and ceiling semantics) once, recording its pre-modification volume in the unwind baseline.
     - **[Agent Call]** Apply matching `AppDeviceRoute` via `IAudioPolicyConfigFactory` if the app is listed in the active profile's `AppDeviceRoutes`.
6. **Device Fallback & Mid-Profile Hotplug Recovery (User Decision — 3A):**
   - For any device slot, the engine picks the first `DEVICE_STATE_ACTIVE` endpoint in its ordered fallback list; if none are connected, that slot is skipped with a warning in the Activity Log and remaining actions still execute.
   - While a profile is active, `IMMNotificationClient` watches for device arrival/removal (`OnDeviceStateChanged` / `OnDeviceAdded` / `OnDeviceRemoved`). If a higher-priority device in the active profile's fallback list becomes available—or the currently active profile-selected device disconnects—the engine automatically switches that slot to the best available device in the fallback list, **provided the user has not manually overridden that slot** during the active profile.
7. **Per-App Routing Persistence & Exited Apps `[Agent Call]`:**
   - Because `SetPersistedDefaultAudioEndpoint` requires a live PID and persists in Windows across restarts, reverting a routed app resets its live PID(s) directly to the baseline/default endpoint.
   - If a routed app exited before the profile reverted, the engine records a pending-reset entry (`ExeName -> target/default`) in `config.json` and resets its route lazily the next time that `.exe` starts (unless another active profile immediately routes it). `ClearAllPersistedApplicationDefaultEndpoints()` is never called.
8. **`PreviousSnapshot` Restore Scope `[Agent Call]`:**
   - In `PreviousSnapshot` mode, a baseline snapshot is captured on the transition from `Idle` to the first active rule. When returning to `Idle`, only fields actually modified by the engine during the active rule chain are restored; fields marked `Unchanged`/`null` or manually overridden by the user are left untouched.
9. **Rule A → Rule B Sharing the Same `ProfileId` `[Agent Call]`:**
   - When transitioning directly between two rules that point to the same `ProfileId`, the engine does **not** perform a full profile re-apply (avoiding clobbering manual edits). It reconciles only the `WildcardDucking` exemption delta between the outgoing trigger `.exe` and the incoming trigger `.exe`.
10. **Startup & Exit Lifecycle `[Agent Call]`:**
    - **Startup:** Evaluate rules immediately on launch. If a rule matches, apply it; if no rule matches, remain `Idle` (do not forcibly overwrite the user's current boot audio state with `DefaultProfile`).
    - **Exit / Logoff:** When the user explicitly exits the app or logs off Windows, leave the current audio state intact without forcing a revert (persist any pending route-reset queue to `config.json`).

### 5.3. User Interface & Daily Workflow (All English)

#### System Tray Icon
- Runs persistently in the notification area; tooltip displays current state (e.g., `SoundOutputInputChanger — Auto: Meeting`).
- Context menu:
  - Status header (`Auto: <Profile>` / `Locked: <Profile>` / `Paused`)
  - Profile switcher submenu (`Auto` + all defined profiles; selecting a profile locks it manually)
  - `Pause Automation` / `Resume Automation`
  - `Open Window`
  - `Exit`
- Double-click opens/focuses the main window. Closing the window (`X`) minimizes to tray by default.

#### Main Window (Fluent Theme, System Light/Dark Adaptive)

```
+-----------------------------------------------------------------------+
|  SoundOutputInputChanger                   [Auto: Default]   [Pause]  |
+-----------------+-----------------------------------------------------+
| > Rules         |  RULES (Priority: Top to Bottom, Drag & Drop)       |
|   Live Mixer    |  [≡] [✓] zoom.exe      | Active Audio -> Meeting    |
|   Settings/Log  |  [≡] [✓] valorant.exe  | Running      -> Gaming     |
|                 |  [+ Add Rule]  [Manage Profiles]                    |
|                 +-----------------------------------------------------+
|                 |  RULE / PROFILE EDITOR                              |
|                 |  Target .exe: [zoom.exe]   [Pick Running App...]    |
|                 |  Trigger: ( ) Running ( ) Foreground (●) Audio/Mic  |
|                 |  Default Output (Multimedia / Comm) + Add Fallback  |
|                 |  Default Input  (Multimedia / Comm) + Add Fallback  |
|                 |  Per-App Routing: [spotify.exe -> Speakers]         |
|                 |  App Volumes:                                       |
|                 |    spotify.exe     [====|------] 35%   [Mute]       |
|                 |    All Other Apps  [==|--------] 20%   [Mute]       |
+-----------------+-----------------------------------------------------+
```

1. **Rules & Profiles:**
   - Drag-and-drop priority rule list (enable toggle, `.exe` icon/name, trigger badge, assigned profile).
   - Shared or per-rule profile management.
   - Running-app picker showing active apps with icons, plus `.exe` file browser.
   - Windows-style 0–100% volume sliders + mute buttons for explicit apps and Wildcard Ducking.
2. **Live Mixer:**
   - Quick selectors for default output/input devices + live two-way master volume sliders & mute.
   - Live list of all active WASAPI app sessions with app icon, name, 0–100% slider, mute toggle, and current per-app output/input device selector.
   - One-click **"Save Current State as Profile"** button capturing active devices, master volumes, per-app routes, and current session volumes into a new profile.
3. **Settings & Activity Log:**
   - Revert mode (`Default Profile` vs `Previous Snapshot`), Default Profile selector, foreground debounce (ms), Start with Windows toggle, Minimize to Tray on Close toggle, Windows Toast notifications toggle.
   - Timestamped Activity Log showing rule transitions, triggers, hotplug switches, and fallback/COM warnings (with a Clear button).

#### Windows Toast Notifications
- When enabled, profile switches trigger a native Windows Toast notification (e.g., Title: `Profile Switched: Meeting`, Body: `Trigger: teams.exe (Active Audio) • Output: Headset`).
- Uses Toast `Tag`/`Group` replacement so rapid updates replace the previous toast instead of flooding Action Center.

## 6. Left to the Builder

- **Solution layout:** Project split inside a single `.sln` (e.g., `Core`, `Audio`, `App`, `Tests`).
- **Core Audio / COM implementation:** Choosing between `NAudio` + custom `IPolicyConfig` / `IAudioPolicyConfigFactory` wrappers vs. direct hand-written Core Audio `ComImport` bindings (must be verified on Windows 11 Build `26300`).
- **UI & tray libraries:** `WPF-UI` (`Wpf.Ui`) or .NET 9 built-in WPF Fluent `ThemeMode="System"`, plus tray library (`H.NotifyIcon.Wpf` or `Hardcodet.NotifyIcon.Wpf`).
- **Toast notification integration:** `Microsoft.Toolkit.Uwp.Notifications` (or WinRT `AppNotificationManager`) with appropriate unpackaged AppUserModelID registration.
- **Process monitoring implementation:** WMI `ManagementEventWatcher` vs. lightweight periodic process snapshot diff (only enabled when needed).
- **Automated test suite:** Unit tests for rule priority resolution, debounce, ceiling ducking, stateful unwind/rollback, manual override tracking, hotplug fallback, shared-profile exemption reconciliation, and snapshot restoration using mocked audio abstractions.
