# Gravity Hub (formerly Antigravity Account Switcher + Context Studio)

<img src="branding/gravity-hub-512.png" width="96" align="right" alt="Gravity Hub icon">

**Gravity Hub** is the new name of this app: Windows (WPF) and macOS Universal (Apple Silicon + Intel). The icon is the Antigravity arch, half painted in Signal Crimson and half still a pencil sketch.

Forked from [`m4tinbeigi-official/antigravity-account-switcher`](https://github.com/m4tinbeigi-official/antigravity-account-switcher) and integrated with [`AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor`](https://github.com/AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor).

## What Was Fixed & Added

1. **Reliable 1-Click Account Switching on Windows (`Antigravity 2.39.0+`)**:
   - Fixed `gemini:antigravity` Windows Credential Manager raw UTF-8 JSON handling (eliminating UTF-16LE mojibake & UTF-8 BOM corruption that broke session restores).
   - Built automatic lossless `.token` repair for previously saved accounts.
   - Added clean shutdown synchronization for both `Antigravity.exe` and `language_server.exe` plus `app_storage.json` username sync so switching never races or falls back to Sign-In.
2. **Accurate Live Multi-Account Quotas Without Switching**:
   - Queries `daily-cloudcode-pa.googleapis.com` (`loadCodeAssist` JETSKI + `retrieveUserQuotaSummary` + `fetchAvailableModels`) concurrently across all saved accounts with automatic OAuth refresh.
   - Displays account tier (`Google AI Pro`, etc.), **Gemini Models** quota + **Claude & GPT (5-Hour & Weekly)** quotas, and per-model breakdown with reset countdowns.
3. **Modern Native Windows WPF Desktop App (`windows-app/`)**:
   - Compiled to a native `/target:winexe` binary (`AntigravitySwitcher.exe`) with dark theme and zero CMD/PowerShell console window.
   - Includes a toggleable Context Monitor tab, optional always-on-top Floating HUD bar, and `In-App Overlay (--remote-debugging-port=0)` launch toggle.
4. **In-Antigravity Context Window Monitor + `/compact` Button (`antigravity-context-plugin/`)**:
   - Ships the `Antigravity Context Monitor` sidecar plugin (`AUX_PANE` + `SIDEBAR` + opt-in in-window Composer Context Ring & Top-Bar overlay) enhanced with a 1-click **`⚡ Compact (/compact)`** button directly inside Antigravity's side pane and composer ring popover.

## Build & Install (Windows)

```powershell
# 1. Build native Windows WPF executable (uses built-in .NET Framework 4.x csc.exe)
powershell -ExecutionPolicy Bypass -File .\windows-app\build.ps1

# 2. Install the integrated Context Window Monitor + /compact plugin into Antigravity
powershell -ExecutionPolicy Bypass -File .\antigravity-context-plugin\install-windows.ps1
```

## Credits

- Base account switcher: [m4tinbeigi-official/antigravity-account-switcher](https://github.com/m4tinbeigi-official/antigravity-account-switcher) (MIT)
- Context window monitor sidecar & overlays: [AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor](https://github.com/AGI-is-going-to-arrive/Antigravity-Context-Window-Monitor) (MIT)
