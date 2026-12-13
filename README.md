# Gravity Hub

<img src="branding/gravity-hub-512.png" width="96" align="right" alt="Gravity Hub icon">

[![Latest Release](https://img.shields.io/github/v/release/benyaminbhz/antigravity-account-switcher?color=E51937&label=Release)](https://github.com/benyaminbhz/antigravity-account-switcher/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20WPF-1A1A1D)](https://github.com/benyaminbhz/antigravity-account-switcher/releases/latest/download/GravityHub.exe)
[![macOS](https://img.shields.io/badge/macOS-12%2B%20Universal%20(arm64%20%2B%20x86__64)-1A1A1D)](https://github.com/benyaminbhz/antigravity-account-switcher/releases/latest/download/GravityHub-macOS-universal.dmg)
[![License: MIT](https://img.shields.io/badge/License-MIT-555555)](LICENSE)

**Gravity Hub** is a native **Windows (WPF)** and **macOS Universal (`arm64` + `x86_64`)** desktop application and in-editor sidecar plugin for **Google Antigravity** (`2.39` & `2.40+`). Switch Google accounts in one click, monitor live Gemini and Claude/GPT quotas across all saved accounts without switching, and manage your active conversation's context window with `/compact` and configurable Auto-Compact directly inside Antigravity.

Forked from [`m4tinbeigi-official/antigravity-account-switcher`](https://github.com/m4tinbeigi-official/antigravity-account-switcher) and integrated with [`AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor`](https://github.com/AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor).

---

## Download & Quick Start

| Platform | Package | Notes |
|---|---|---|
| **Windows 10 / 11 (x64)** | [**`GravityHub.exe`**](https://github.com/benyaminbhz/antigravity-account-switcher/releases/latest/download/GravityHub.exe) | Portable single-file native WPF app. Uses built-in .NET Framework 4.8 — zero extra runtime needed. |
| **macOS 12+ (Apple Silicon & Intel)** | [**`GravityHub-macOS-universal.dmg`**](https://github.com/benyaminbhz/antigravity-account-switcher/releases/latest/download/GravityHub-macOS-universal.dmg) | Drag `GravityHub.app` to `/Applications`. Includes menu-bar live quota display. |
| **macOS 12+ (Zip Archive)** | [**`GravityHub-macOS-universal.zip`**](https://github.com/benyaminbhz/antigravity-account-switcher/releases/latest/download/GravityHub-macOS-universal.zip) | Direct `.app` bundle archive. |

> **macOS first-run note:** Because release builds are ad-hoc signed, if macOS Gatekeeper blocks the first launch, run once in Terminal:
> ```bash
> xattr -cr /Applications/GravityHub.app
> ```

---

## Features

1. **Reliable 1-Click Account Switching (`Antigravity 2.39 & 2.40+`)**
   - Supports both legacy (`gemini:antigravity` / `antigravity`) and Antigravity `2.40+` unified (`gemini:antigravity-unified` / `antigravity-unified`) credential stores on Windows Credential Manager and macOS Keychain.
   - Normalizes raw UTF-8 JSON (eliminating legacy UTF-16LE / BOM corruption and `go-keyring-base64:` mismatches) and syncs `app_storage.json`.
   - Cleanly stops `Antigravity` and `language_server` before swapping credentials so switches never race or fall back to Sign-In.

2. **Live Multi-Account Quotas Without Switching**
   - Queries `daily-cloudcode-pa.googleapis.com` (`loadCodeAssist` JETSKI + `retrieveUserQuotaSummary` + `fetchAvailableModels`) concurrently across all saved accounts with automatic OAuth token refresh.
   - Handles Protobuf3 JSON zero-omission (`0.0` remaining) and nested `groups[].buckets[]` responses accurately.
   - Displays plan tier (`Google AI Pro`, etc.), **Gemini Models**, **Claude & GPT (Weekly)**, and **Claude & GPT (5-Hour)** quotas with live reset countdowns (and in the macOS menu bar dropdown).

3. **In-Antigravity `Simple Context & Auto-Compact` Sidecar + 1-Click `Open in Antigravity ↗`**
   - Clicking **`Open in Antigravity ↗`** inside Gravity Hub automatically installs/enables the `antigravity-context-monitor` plugin, pre-seeds the Aux Pane, and brings Antigravity to focus.
   - Inside Antigravity, the sidecar provides a clean single-screen context gauge, **Per-Task Token Usage** breakdown, a 1-click **`Compact Now (/compact)`** button, and **Auto-Compact** configurable by percentage (`%`) or token count (`k`).

4. **Tactile 3-Color UI & Optional Windows Floating HUD**
   - Built with a distraction-free 3-tab layout (`Accounts` | `Context` | `Settings`), **Warm Carbon** (dark) and **Warm Stone** (light) themes, **Signal Crimson** (`#E51937`) primary actions, and `--pds-*` CSS isolation so Antigravity host themes never bleed into the sidecar.
   - Windows app includes an optional always-on-top **Floating HUD** widget and `In-App Overlay (--remote-debugging-port=0)` launch toggle.

---

## Repository Layout

```text
├── windows-app/                 # Native C# WPF desktop app (.NET Framework 4.x)
│   ├── Program.cs
│   ├── NativeCredAndAccountStore.cs
│   ├── QuotaAndLsClient.cs
│   ├── MainWindow.cs
│   ├── FloatingHudWindow.cs
│   └── build.ps1                # Compiles GravityHub.exe using built-in csc.exe
├── macos-app/                   # Native Swift AppKit + WKWebView macOS Universal app
│   ├── Sources/main.swift
│   ├── Resources/gravity-hub.iconset/
│   ├── Info.plist
│   └── build_macos.sh           # Builds arm64 + x86_64 Universal .app, .zip & .dmg
├── antigravity-context-plugin/  # Simple Context & Auto-Compact Antigravity plugin
│   ├── plugin.json
│   ├── assets/logo.svg
│   ├── sidecars/context_monitor/
│   ├── skills/context-monitor/
│   ├── install-windows.ps1
│   └── install-macos.sh
├── branding/                    # SVG, ICO, PNG, and macOS iconset assets
├── GravityHub.bat               # Windows convenience launcher
├── switcher_windows.ps1         # Legacy PowerShell CLI fallback
└── .github/workflows/release.yml
```

---

## Build from Source

### Windows
```powershell
# 1. Build native Windows WPF executable (uses built-in .NET Framework 4.x csc.exe)
powershell -ExecutionPolicy Bypass -File .\windows-app\build.ps1

# 2. (Optional) Install the Context & Auto-Compact plugin manually
#    (GravityHub.exe also installs it automatically when you click "Open in Antigravity")
powershell -ExecutionPolicy Bypass -File .\antigravity-context-plugin\install-windows.ps1
```

### macOS
```bash
# 1. Build Universal macOS app (.app, .zip, and .dmg in macos-app/dist/)
chmod +x ./macos-app/build_macos.sh
bash ./macos-app/build_macos.sh

# 2. (Optional) Install the Context & Auto-Compact plugin manually
bash ./antigravity-context-plugin/install-macos.sh
```

---

## Privacy & Security

- All OAuth tokens, saved account snapshots, and settings stay **100% local** on your machine (Windows Credential Manager / macOS Keychain and `~/.gemini/accounts/`).
- No analytics, external telemetry, or third-party servers are used — quota requests communicate solely with Google's official `oauth2.googleapis.com` and `daily-cloudcode-pa.googleapis.com` endpoints and your local Antigravity `language_server`.

## Credits

- Base account switcher: [m4tinbeigi-official/antigravity-account-switcher](https://github.com/m4tinbeigi-official/antigravity-account-switcher) (MIT)
- Context window monitor concept: [AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor](https://github.com/AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor) (MIT)
