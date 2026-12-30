**English** | [简体中文](README_ZH.md)

# JAVIS Desk

**An ultra-fast, zero-dependency Windows GUI automation and DXGI screen perception engine for AI agents.**

Give any AI agent eyes and hands on a Windows desktop through a tiny command-line interface. JAVIS Desk compiles with the C# compiler built into Windows .NET Framework 4.x into two executables, each **under 100 KB**. No Python, Node.js, .NET SDK, or third-party packages are required.

- **`javis-desk.exe`** — a single-shot CLI with JSON output for cursor, keyboard, mouse, window, clipboard, and macro operations.
- **`javis-eye.exe`** — a lightweight background daemon that continuously publishes the latest screen image and UI Automation state, with optional signed webhook triggers.

## Features

### Independent virtual cursor & non-intrusive input
- A **pure black virtual cursor** glides smoothly across the screen without taking over the user's real mouse. When clicks, drags, or scrolls need the system pointer, they use it only briefly and then restore its position.
- **Batched Unicode `SendInput` typing** enters Chinese, emoji, and other Unicode text without touching the clipboard.
- **Multi-step `batch` execution** runs semicolon-separated commands in one process and returns structured JSON for every step.
- DPI-aware coordinates, coordinate-grid screenshots, highlight overlays, and a top-left-corner emergency stop.

### DXGI Desktop Duplication + UIA hot cache (`javis-eye`)
- **GPU-accelerated capture in ~12 ms**, using direct COM interop.
- **Automatic GDI fallback** when DXGI is unavailable or lost, such as after locking the screen or entering a secure UAC desktop. The daemon periodically retries DXGI.
- **UI Automation hot cache** reuses the active window's control tree for up to 1.2 seconds and refreshes immediately when the active window changes.
- **Optional signed webhook watch triggers** notify an agent when window titles, control text, or screen changes match a rule.

### High-frequency atomic macros (`javis-desk`)
- **DPI-aware seamless window tiling**: `tile` and `split` dynamically compensate for invisible DWM window borders, eliminating gaps between adjacent windows.
- **Clipboard file and image injection**: `clip-file` and `clip-img --crop` put a file, or a whole or cropped image, directly on the clipboard.
- **One-shot AI app dispatch**: `send-ai` focuses an open chat application, pastes an optional file or image, finds the input area, types a message, and sends it.

## Architecture

```text
AI agent / shell script
        │
        ├──────────────► javis-desk.exe ──► Win32 SendInput · DWM · Clipboard · UIA
        │                    │
        │                    └── JSON results
        │
        └── reads files ◄── javis-eye.exe ◄── DXGI Desktop Duplication (GDI fallback)
                              │          ◄── UI Automation (hot cache)
                              │
                              ├── dist/eye-latest.jpg
                              ├── dist/eye-state.json
                              └── optional signed HTTPS webhook
```

## Performance

Measured on a local Windows machine. Results vary with hardware, display resolution, and the target application.

| Operation | Measured time |
| --- | --- |
| DXGI frame capture | ~12 ms |
| GDI frame capture (comparison) | 21–35 ms |
| Unicode typing, 19 characters | 44 ms |
| `clip-file` | 5.5 ms |
| `clip-img` | 11.9 ms |

## Build

Requires Windows with the built-in .NET Framework 4.x and Windows PowerShell 5.1 or PowerShell 7. DXGI Desktop Duplication requires Windows 8 or later; Windows 10/11 is recommended.

```powershell
.\build.ps1
```

If your execution policy prevents running local scripts, use:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

The script uses `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, falls back to the 32-bit Framework compiler if necessary, and produces `dist/javis-desk.exe` and `dist/javis-eye.exe`. Stop the daemon before rebuilding, because Windows locks running executables.

## Quick start

```powershell
$desk = ".\dist\javis-desk.exe"

& $desk status
& $desk windows
& $desk screen --fast --grid --out "$env:TEMP\screen.jpg"
& $desk tree --title "Notepad" --depth 4 --limit 120

& $desk batch 'focus "Notepad"; sleep 100; type "Hello 你好"'
& $desk split "Notepad" "Calculator"

Start-Process .\dist\javis-eye.exe
Get-Content .\dist\eye-state.json -Encoding UTF8
```

## CLI reference

### `javis-desk`

Window titles are matched by case-insensitive substring. Quote titles and paths that contain spaces. Coordinates are physical pixels. `--ms` controls movement or highlight duration; `--linger` (alias `--hold`) controls how long the virtual cursor remains visible. Durations range from 0 to 60000 ms.

| Command | Description |
| --- | --- |
| `help \| --help \| -h` | Show help. |
| `status` | Show screen size, real and virtual cursor positions, active window, monitors, and failsafe information. |
| `notify <running\|done\|error\|idle> "message"` | Write task status to `%USERPROFILE%\.javis-desk\task-status.json` for a companion HUD. The message is optional for `idle`. |
| `screen [--grid] [--step 100] [--fast] [--out <path>]` | Capture the primary screen. Default: full-resolution PNG saved in the system temporary directory. `--fast` saves a half-size JPEG; `--grid` overlays coordinates with spacing set by `--step` (minimum 10). |
| `windows` | List visible windows with handles, process IDs, titles, and bounds. |
| `focus "<title>"` | Bring a matching window to the foreground. |
| `tree [--title "<substring>"] [--depth 4] [--limit 120]` | Read the UI Automation control tree of the active or matching window, including control centers. |
| `highlight <x> <y> <w> <h> [--label "<text>"] [--ms 1200]` | Highlight a screen rectangle with an optional label. |
| `move <x> <y> [--ms 15] [--linger 15] [--label "<text>"] [--real]` | Move the virtual cursor. `--real` also moves the real mouse. |
| `click <x> <y> [--button left\|right\|middle] [--double] [--label "<text>"] [--ms 15] [--linger 15] [--no-restore]` | Click at a position. `--double` double-clicks; `--no-restore` leaves the real mouse at the target. |
| `drag <x1> <y1> <x2> <y2> [--ms 15] [--linger 15] [--label "<text>"] [--no-restore]` | Drag the left mouse button between two positions. |
| `scroll <delta> [--x <x> --y <y>] [--ms 160] [--linger 15] [--label "<text>"]` | Scroll by wheel steps. Positive values scroll up, negative values scroll down; at most 100 steps per command. `--x` and `--y` must be used together. |
| `type "<text>" [--enter]` | Type Unicode text through `SendInput`; `--enter` presses Enter afterwards. |
| `key "<combo>"` | Send a key or shortcut, e.g. `ctrl+c`, `alt+tab`, `win+r`, `enter`, `f5`. |
| `batch "<cmd1>; <cmd2>; ..."` | Run multiple commands in one process. Supports every `javis-desk` action plus `sleep <ms>` / `wait <ms>` (0–60000). Stops at the first failure; nested batches are not supported. |
| `tile <title> <left\|right\|max\|min\|restore>` | Place a window on the left or right half of its monitor, or maximize, minimize, or restore it. |
| `split <leftTitle> <rightTitle>` | Place two different windows on the left and right halves and report the visible gap. |
| `clip-file <path>` | Copy an existing file to the clipboard as a file drop list. |
| `clip-img <path> [--crop x,y,w,h]` | Copy an image to the clipboard, optionally cropped to a rectangle in image pixels. |
| `send-ai <appTitle> [text] [--file <path>] [--img <path>] [--crop x,y,w,h] [--no-enter]` | Focus an open application, optionally paste one file or image, type text, and press Enter. `--no-enter` leaves the message unsent. |

`batch` takes a semicolon-separated string, not a JSON array. Use double quotes around arguments that contain spaces or semicolons. Each step emits JSON followed by a JSON summary.

**Exit codes:** `0` success, `1` error, `2` usage error or unknown command, `42` aborted by the failsafe. Move the real mouse into the top-left corner of the primary screen (`x ≤ 5` and `y ≤ 5`) to trigger the emergency stop.

Clipboard and dispatch examples:

```powershell
$desk = ".\dist\javis-desk.exe"

& $desk clip-file ".\README.md"
& $desk clip-img "$env:TEMP\screen.jpg" --crop "100,100,640,360"
& $desk send-ai "ChatGPT" "Describe this image" --img "$env:TEMP\screen.jpg" --no-enter
& $desk send-ai "ChatGPT" "Summarize this file" --file ".\README.md"
```

`send-ai` requires the target application to be open already. It accepts either `--file` or `--img`, not both. Attachments replace the current clipboard contents and remain there. Keep the mouse and keyboard untouched briefly while dispatch sends input.

### `javis-eye`

| Command | Description |
| --- | --- |
| `javis-eye.exe` | Start the background daemon with default settings. |
| `javis-eye.exe [start] [--interval-ms <1..60000>]` | Start with a custom capture interval in milliseconds. `--interval-ms=<value>` is also accepted; `start` and `--start` are optional. |
| `javis-eye.exe --status` | Print JSON with whether the daemon is running, its PID, state age, active window, and control count. Alias: `status`. |
| `javis-eye.exe --stop` | Stop the daemon. If it does not exit within 3.5 seconds, it is terminated. Alias: `stop`. |
| `javis-eye.exe --help` | Show help. Aliases: `-h`, `help`, `/?`. |

Only one daemon instance runs at a time. Stop and restart it to change its interval. Because it is built as a Windows GUI executable, PowerShell may not wait for it or always show its console output; pipe commands to `Out-Default` or use `Start-Process -Wait -RedirectStandardOutput` when you need to capture output.

```powershell
Start-Process .\dist\javis-eye.exe -ArgumentList "--interval-ms 200"
.\dist\javis-eye.exe --status | Out-Default
.\dist\javis-eye.exe --stop | Out-Default

# Alternative: configure the interval through the environment
$env:JAVIS_EYE_INTERVAL_MS = "100"
Start-Process .\dist\javis-eye.exe
```

**Refresh defaults:** DXGI waits up to 80 ms for a new frame. DXGI loop iterations are paced to at least 16 ms, including iterations with no new image content. Changed DXGI frames update the saved image and state at most about every 40 ms. GDI fallback captures run on a 280 ms cycle. `--interval-ms` overrides `JAVIS_EYE_INTERVAL_MS` and sets the pacing for both backends; saving and encoding still follow the update throttles. Higher intervals reduce CPU usage.

`javis-eye` targets the primary screen. The DXGI backend reads the first output of the default adapter and supports 8-bit BGRA frames; unsupported formats fall back to GDI.

## Runtime files

| File | Description |
| --- | --- |
| `%USERPROFILE%\.javis-desk\task-status.json` | Task status written by `javis-desk`. |
| `%USERPROFILE%\.javis-desk\cursor.state` | Last virtual cursor position. |
| `dist/eye-latest.jpg` | Latest half-resolution screen image from `javis-eye`. |
| `dist/eye-state.json` | Latest screen metadata, windows, controls, capture backend, and timings. |
| `dist/eye-watch.json` | Optional watch rules, created by you. |
| `dist/javis-eye.log` | Daemon log. |
| `dist/webhook.url`, `dist/webhook.secret` | Optional webhook endpoint and signing secret. |

All `javis-eye` files live next to `javis-eye.exe`, so keep the executable in a writable directory. These files are ignored by Git because they can contain screen contents, window titles, or credentials.

## Webhook watch rules

Webhooks are disabled until both `webhook.url` and `webhook.secret` exist. The endpoint must use HTTPS.

```powershell
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText("$PWD\dist\webhook.url", "https://example.com/javis-webhook", $utf8)
[System.IO.File]::WriteAllText("$PWD\dist\webhook.secret", "replace-with-a-long-random-secret", $utf8)
```

Create `dist/eye-watch.json`:

```json
{
  "rules": [
    {
      "id": "notepad-open",
      "enabled": true,
      "titleContains": "Notepad",
      "controlTextContains": "File",
      "minChangePct": 0,
      "cmd": "Notepad is open; inspect the current state",
      "cooldownSec": 30,
      "oneShot": false
    }
  ]
}
```

A top-level JSON array is also accepted. The file is reloaded automatically when it changes.

| Field | Default | Meaning |
| --- | --- | --- |
| `id` | `rule-<n>` | Rule identifier. |
| `enabled` | `true` | Whether the rule is active. |
| `titleContains` | empty | Case-insensitive substring matched against the active or any visible window title. |
| `controlTextContains` | empty | Case-insensitive substring matched against cached control names. |
| `minChangePct` | `0` | Minimum percentage of the sampled screen that changed. |
| `cmd` | required | Nonempty message included in the webhook payload. It is **not** executed locally. |
| `cooldownSec` | `30` | Minimum seconds between triggers; minimum value 1. |
| `oneShot` | `false` | Disable the rule after its first trigger. |

All specified conditions must match, and at least one condition is required. Rules are evaluated whenever the daemon performs a full update.

The daemon sends a JSON `POST` containing `cmd`, `source`, `watchId`, and `context`. The context includes window and control information and the local path of the latest image; the image itself is not uploaded. Verify the signature header:

```text
X-Javis-Signature: t=<unix-seconds>,v1=<hex HMAC-SHA256>
v1 = HMAC-SHA256(secret, "<unix-seconds>.<raw JSON request body>")
```

Receivers should verify the signature against the raw body and reject stale timestamps to prevent replay.

## Project structure

```text
src/
  JavisDesk/
    JavisDesk.cs       # CLI, input, virtual cursor, screenshots, UIA, batches
    JavisMacros.cs     # Window tiling, clipboard, AI dispatch
  JavisEye/
    JavisEye.cs        # Capture daemon, UIA cache, watch rules, webhooks
    DxgiCapture.cs     # DXGI / Direct3D 11 COM interop
build.ps1              # Build script
LICENSE
README.md
README_ZH.md
```

## Roadmap

- [ ] **JavisBar floating HUD** — coming soon: a floating status bar for live task progress and quick commands.
- [ ] HDR / FP16 frame conversion to sRGB in the DXGI backend.
- [ ] Capture support for selecting among multiple monitors.

## License

Released under the [MIT License](LICENSE). © 2026 Chenghao Zhang.
