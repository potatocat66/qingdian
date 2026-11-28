# QingDian (轻点)

> A lightweight, modern, scriptable automation tool for Windows:
> auto-clicker, macros and recording/playback.

**English** | [简体中文](README.md)

[![build](https://github.com/potatocat66/qingdian/actions/workflows/build.yml/badge.svg)](https://github.com/potatocat66/qingdian/actions/workflows/build.yml)
[![license](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4)](https://github.com/potatocat66/qingdian)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download)

![Main window](docs/screenshots/click.png)

## Features

- **5 click modes** — single, double, hold, alternate left/right, burst-then-pause
- **Human-like jitter** — interval ±ms and position ±px, anchored to the start point (no drift)
- **Per-macro click profile** — each macro remembers its own mode and parameters
- **Macros** — click / wait / key / scroll / find-color / find-image / call-macro
- **Image search** — 8× pyramid prefilter + local refine + multi-scale (1.0 / 0.95 / 1.05); ~1.2 s for a 100×60 template on a 1920×1080 screen
- **Script language v2** — variables, expressions, `if/elif/else`, `while`, `for`, `break/continue`, built-in functions; bilingual keywords, per-line errors
- **Recorder** — mouse clicks, wheel, keyboard, modifier combos, mouse trajectories (with simplification)
- **Tray** — close to tray and keep hotkeys alive; start/stop from the tray menu
- **Fault isolation** — each feature is guarded independently; one failing feature cannot take down the others
- **Config migration** — export/import a zip with macros, settings and image templates
- **UI languages** — Simplified Chinese / English (switch in Settings, applies instantly)
- **Beginner friendly** — first-run three-step guide plus built-in Help
- **Windows 10 / 11** — minimum Windows 10 1809, PerMonitorV2 high-DPI aware

## Screenshots

| Clicker | Macros |
|---|---|
| ![](docs/screenshots/click.png) | ![](docs/screenshots/macro.png) |

| Settings | Recorder |
|---|---|
| ![](docs/screenshots/settings.png) | ![](docs/screenshots/record.png) |

## Hotkeys

| Key | Action |
|---|---|
| `F8` | start / stop clicking |
| `F9` | start / stop the selected macro |
| `F12` | emergency stop (clicker + macro) |

All hotkeys are configurable in Settings. Prefer keys not used by your games.

## Requirements

> Skip this section with the **portable** build — no runtime installation is needed.

- Windows 10 1809 (build 17763) or newer / Windows 11 (x64)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download) (x64)
- [Windows App Runtime 1.8](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)

### Install the runtimes (first run)

One command each with winget:

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
winget install Microsoft.WindowsAppRuntime.1.8
```

Or download manually:

1. .NET 10 Desktop Runtime x64: https://dotnet.microsoft.com/download/dotnet/10.0
2. Windows App Runtime 1.8 x64: https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads

> Without them the app does nothing on launch, or reports a missing
> `Windows App Runtime` / `.NET Desktop Runtime`. No reboot is needed after installing.

## Download

Pick the right package on the [Releases](https://github.com/potatocat66/qingdian/releases) page:

| Edition | File | Size | Runtime install needed |
|---|---|---|---|
| **Lightweight (recommended)** | `QingDian-win-x64.zip` | 10.4 MB | yes (once) |
| **Portable** | `QingDian-win-x64-selfcontained.zip` | 84.2 MB | **no** |

- **Lightweight**: install the .NET 10 Desktop Runtime and Windows App Runtime 1.8 first (see Requirements below)
- **Portable**: bundles both runtimes — extract and run `WinUIClicker.exe`, nothing to install

> The lightweight build is also mirrored in the repo: [`release/QingDian-win-x64-v1.3.0.zip`](release/QingDian-win-x64-v1.3.0.zip).

## Project layout

```
qingdian/
├─ src/                  WinUI 3 application
│  ├─ Assets/            app icon
│  ├─ App.xaml(.cs)      entry point
│  ├─ MainWindow.xaml(.cs)  main UI
│  ├─ MacroRunner.cs     macro engine (click / image / color)
│  ├─ Recorder.cs        global input recorder
│  ├─ ScriptParser.cs    script DSL
│  ├─ TrayIcon.cs        tray icon & menu
│  └─ …                  hotkeys / input injection / guards / packaging
├─ tests/Harness/        24 assertions (no GUI required)
├─ scripts/build.ps1     build + pack helper
├─ docs/screenshots/     screenshots
├─ .github/              CI and issue/PR templates
└─ README / CHANGELOG / CONTRIBUTING / LICENSE
```

## Build

```powershell
dotnet build src/WinuiClicker.csproj -c Release -r win-x64
```

Output: `src\bin\Release\net10.0-windows10.0.19041.0\win-x64\`

Or use the helper script:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Zip
```

> **Do not** use `dotnet publish` for WinUI 3 projects — the output is missing `.xbf` / `.pri`
> and the app crashes on startup. Use the `dotnet build` output directory instead.

## Tests

```powershell
dotnet run --project tests/Harness/Harness.csproj -c Release
```

24 assertions covering the script parser, fault isolation and safe zip extraction (no GUI needed).


## Script language

The “Script…” dialog for a macro accepts a small language (keywords in English or Chinese, `#` / `//` comments):

```text
set total = 0
for i = 1 to 5
  set total = total + i
end

if total >= 15
  click (random(0, 1920)) (random(0, 1080)) left
  log "done: " + total
end
```

- **Variables**: `set x = expression` (also `+= -= *= /=`, `$x` syntax)
- **Expressions**: `+ - * / %`, comparisons, `&& || !`, parentheses, string concatenation
- **Conditions**: `if / elif / else … end`
- **Loops**: `while … end`, `for i = 1 to 10 [step 2] … end`, `loop 5 … end`
- **Flow**: `break` / `continue`
- **Built-ins**: `random randomf abs min max round floor ceil sqrt pow len upper lower contains str num`
- **Built-in variables**: `mouse_x mouse_y screen_w screen_h now tick count found found_x found_y`
- **Find color/image**: `findcolor #12AB34 10 2000`, `findimage "Data/shots/a.png" 0.9` — results populate `found/found_x/found_y` for `if` checks
- **Expressions in commands**: `click (x + 10) (y * 2) left`, `wait 0.5 + 0.2`
- **Safety limits**: 200k script characters, 20k actions; runaway loops are stopped by step/iteration limits
## Compatibility notes

- **Elevated targets** — Windows UIPI blocks input from lower-integrity processes; use
  “Restart as administrator” in Settings.
- **Legacy apps/games** — if clicks are ignored, enable “Legacy click compatibility”
  (switches to `mouse_event`).
- **Anti-cheat** — kernel-level protection may block all user-mode input simulation;
  this project does not attempt to bypass it.

## Known limitations

- Multi-scale matching covers ±5% only
- Image search is slower than OpenCV template matching (no heavy dependencies by design)
- In-process isolation cannot catch `AccessViolation` / stack overflow

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Issues and pull requests are welcome.

## Disclaimer

Use this tool only for legitimate automation (testing, repetitive-task assistance, etc.).
Comply with the terms of service of the software you interact with and with local law.
You are responsible for any consequences of using this tool.

## License

[MIT](LICENSE)






