# Contributing to RemEx

Thanks for your interest in contributing! This document covers how to set up the project, build each target, and submit changes.

---

## Prerequisites
- [Android Studio](https://developer.android.com/studio/) or a standalone JDK 17+ and Android SDK with `ANDROID_HOME` set
  - **New to Android development?** See our comprehensive [Android Setup Guide](ANDROID_SETUP.md) for step-by-step instructions
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- An IDE that supports .NET — Visual Studio 2022+, Rider, or VS Code with the C# Dev Kit

If you just want to try the app rather than build it, the Android client is available through
[Google Play](https://play.google.com/store/apps/details?id=com.clindsay94.remex).

---

## Project Structure

```text
Remex.sln                    .NET solution
├── remex.core/              Shared models, messages, and validation logic
│                            ↳ Also compiled as libRemexCore.so (NativeAOT) for Android JNI
├── remex.agent/             ★ THE PC SIDE — one always-elevated, in-session Avalonia app
│                            (in-process ASP.NET host: Minimal APIs + WebSocket + mDNS;
│                            dashboard UI; screen capture; input injection; telemetry)
├── remex.desktop/           Legacy folder — shared Avalonia views/viewmodels, compiled INTO
│                            remex.agent as a library. It has NO runnable entry point of its own.
├── remex.agent.windows/     Windows-only WGC screen-capture backend (net10.0-windows)
├── remex.agent.native.linux/ Linux PipeWire capture and input injection (C, built with CMake)
├── remex.android/           ★ THE ONLY CLIENT — Kotlin + Jetpack Compose + JNI → libRemexCore.so
├── remex.branding/          Shared branding assets and the splash scenes
├── *.tests/                 Test projects, plus remex.desktop.render.tests for UI screenshots
├── docs/                    Architecture, security, changelog, and engineering guidelines
├── scripts/                 Utility scripts (autostart logon-task installer, android-fresh pipeline)
└── installer/               Build scripts for Windows (Inno Setup) and Linux (bash)
```

---

## Build & Run

There is **one PC-side app** (`remex.agent`) and **one client** (the Android app). There is no
separate desktop client to run — `remex.desktop` is a library folded into `remex.agent`.

```bash
# Run the PC side (in-process host + dashboard UI) from source
dotnet run --project remex.agent

# Linux only — check screen-capture prerequisites first
dotnet run --project remex.agent -- --doctor
```

### Tests
```bash
dotnet test Remex.sln
```

---

## Publish

`build-remex.ps1` is the main build script on both Windows and Linux (run it with `pwsh`); see
[BUILDING.md](BUILDING.md). The scripts below are the individual steps.

### Linux Packages
The Linux build produces a single `remex-agent` `.tar.gz` archive with an automated `install.sh` script.
```bash
# From repo root
./installer/build-linux.sh
```

### Windows Installer (Inno Setup)
Requires [Inno Setup 6+](https://jrsoftware.org/isinfo.php). The script publishes `remex.agent`, then compiles the installer (`RemEx-v<version>-Setup.exe`):
```powershell
# From repo root
pwsh ./installer/build-installer.ps1

# Force a specific flow if needed
pwsh ./installer/build-installer.ps1 -Target Windows
pwsh ./installer/build-installer.ps1 -Target Linux
```

### Native Android App (`remex.android`)
The app loads `libRemexCore.so`, built from `remex.core`. Gradle builds it for you, so you also need the
.NET Android workload (`dotnet workload install android`) and the Android NDK `30.0.14904198`.
```powershell
# Build + Verify + Install (recommended)
.\scripts\android-fresh.ps1 -Configuration Release -Install
```

---

## Development Guidelines
We have established strict architectural patterns to ensure "Production Readiness." All contributions must adhere to these guidelines:
- [**Async/Await Patterns**](ASYNC_GUIDELINES.md) — Mandatory for all async code.
- [**Null Safety**](NULL_SAFETY_GUIDELINES.md) — Comprehensive rules for handling nullable types.
- [**Validation**](VALIDATION_GUIDELINES.md) — Unified validation logic for all network-facing services.

---

## Versioning

### .NET Projects
Managed centrally in `Directory.Build.props`.

### Android Native App
Managed in `remex.android/app/version.properties`:
```properties
versionCode=43
versionName=4.0.1
```

Use `.\gradlew remexPublishRelease` from the `remex.android/` directory to auto-increment these values and prepare a release build.
Use `.\gradlew remexFreshAssembleRelease` from the `remex.android/` directory to build a release build without incrementing version.

---

## Submitting Changes

1. Fork the repository and create a feature branch.
2. Ensure all tests pass: `dotnet test Remex.sln`.
3. Follow existing code style and naming conventions.
4. **Important:** All new features or bug fixes must include corresponding tests and adhere to our [project rules](../.claude/CLAUDE.md).
5. Open a pull request against `main`.

---

## License
By contributing, you agree that your contributions will be licensed under the [MIT License](../LICENSE).
