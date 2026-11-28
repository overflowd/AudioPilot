<p align="center">
  <img src="assets/icon.png" width="112" height="112" alt="AudioPilot icon" />
</p>

<h1 align="center">AudioPilot</h1>

<p align="center">
  <strong>Automatic Windows audio device switching, per-app endpoint routing, and volume profiles driven by active applications.</strong>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?style=flat-square" alt="Windows 10 / 11" />
  <img src="https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?style=flat-square" alt=".NET 9.0 WPF" />
  <img src="https://img.shields.io/badge/Audio-WASAPI%20%2B%20Core%20Audio-22D3EE?style=flat-square" alt="WASAPI + Core Audio" />
</p>

---

**AudioPilot** is a lightweight Windows system-tray utility and live audio mixer that switches your default output/input devices, routes individual apps to specific audio endpoints, and adjusts per-app or background volumes automatically whenever a configured `.exe` starts, takes focus, or begins using audio/microphone.

For example, when a meeting app activates audio, AudioPilot can switch your headset and microphone, duck background media players to a 20% ceiling, and cleanly restore everything once the call ends — without ever fighting manual volume or device changes you make yourself.

## Features

- **Three Trigger Modes per Rule**
  - **Process Running** — matches while the target `.exe` is running.
  - **Foreground Window** — matches while the target `.exe` is the active window (event-driven via `SetWinEventHook` with configurable debounce to prevent Alt+Tab flickering, plus UWP `ApplicationFrameHost.exe` child-process resolution).
  - **Active Audio / Mic Session** — matches only while the target `.exe` has an active WASAPI playback or capture session, so idle tray apps never lock a profile.
- **Deterministic Priority Engine & Automatic Unwind**
  - Drag-and-drop priority ordering; the highest-priority matching rule wins.
  - Leaving a profile automatically unwinds app-level volumes and per-app routes it changed before applying the next profile or reverting to your **Default Profile** / **Previous Snapshot**.
- **Full Audio Control per Profile**
  - **Default Output & Input Devices** — supports Multimedia/Console and Communications roles together or separately, with ordered fallback device lists when a primary headset/DAC is disconnected.
  - **Mid-Profile Hotplug Recovery** — automatically upgrades to a higher-priority device when it connects (or drops to the next fallback on disconnect), unless you manually overrode that slot.
  - **Per-App Endpoint Routing** — routes specific `.exe` processes to dedicated output/input devices via Windows' `IAudioPolicyConfigFactory` without ever wiping unrelated Windows Settings routes.
  - **Per-App Volumes & Ceiling Wildcard Ducking** — Windows-style 0–100% sliders and mute controls for individual apps plus an "All Other Apps" ceiling that lowers louder background apps without boosting quieter ones or unmuting muted sessions.
- **Respects Manual Changes**
  - Uses WASAPI `EventContext` GUID tracking so AudioPilot never overwrites manual device or volume changes you make while a rule is active.
- **Live Mixer & One-Click Profile Capture**
  - Real-time Windows-style volume sliders, mute toggles, and per-app device routing dropdowns synchronized two-way with WASAPI.
  - **Save Current State as Profile** captures your current default devices, master volumes, per-app routes, and session levels into a reusable profile in one click.
- **Quiet Background Operation**
  - Native `.NET 9` WPF Fluent UI (automatically follows Windows Light/Dark mode), zero third-party UI/audio NuGet dependencies, single-instance enforcement, system tray quick profile locking and pause/resume, optional Windows Toast notifications, Activity Log, and standard-user Start with Windows support.

## Requirements

- **Windows 10 (1903+)** or **Windows 11**
- **.NET 9 SDK** (for building from source)
- Standard user privileges (no Administrator/UAC elevation required)

## Build & Run

```powershell
# Run the full test suite
dotnet test SoundOutputInputChanger.sln

# Build Release binary
dotnet build SoundOutputInputChanger.sln -c Release

# Launch AudioPilot
.\src\SoundOutputInputChanger.App\bin\Release\net9.0-windows10.0.19041.0\SoundOutputInputChanger.App.exe
```

Pass `--minimized` to start directly in the system tray. Configuration is stored atomically at:

```text
%LocalAppData%\SoundOutputInputChanger\config.json
```

## Architecture

```text
SoundOutputInputChanger.sln
├── src/
│   ├── SoundOutputInputChanger.Core/   # Pure .NET 9 rule engine, rollback/snapshot state machine, config store
│   ├── SoundOutputInputChanger.Audio/  # WASAPI, IPolicyConfig, IAudioPolicyConfigFactory COM interop & hooks
│   └── SoundOutputInputChanger.App/    # Fluent WPF UI, Live Mixer, system tray, single-instance, Windows Toasts
├── tests/
│   └── SoundOutputInputChanger.Tests/  # 97 xUnit unit, ViewModel, and read-only host COM smoke tests
├── assets/
│   └── icon.png                        # Application icon
└── docs/superpowers/                   # Design specification and implementation plan
```

## License

MIT
