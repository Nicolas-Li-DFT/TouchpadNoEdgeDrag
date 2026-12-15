# TouchpadNoEdgeDrag

**English** | [简体中文](README.zh-CN.md)

Stop your Windows Precision Touchpad cursor from drifting or continuing to move when you click-drag to the edge of the trackpad.

---

## Why This Exists

On Windows 10/11 laptops with a **Windows Precision Touchpad**, holding the left mouse button and dragging (e.g., selecting text or moving a window) to the edge of the touchpad triggers a built-in kernel behavior (`PTPElasticDragMode` in `win32kbase.sys`). Even after your finger stops moving at the border, the cursor keeps creeping along the previous direction.

Unlike legacy Synaptics (*EdgeMotion*) or ELAN (*Smart Motion*) control panels, Microsoft exposes **no Settings toggle and no registry switch** to disable this edge-drag continuation.

**TouchpadNoEdgeDrag** fixes it cleanly in pure user mode:
- **Zero drivers, zero system patching** — single ~20 KB compiled executable from one C# source file (`TouchpadNoEdgeDrag.cs`), built with Windows' inbox .NET Framework compiler.
- **Zero external dependencies** — no NuGet packages, no runtime downloads.
- **External mice untouched** — automatically passes through 100% of events when no finger is on the touchpad.
- **One-click permanent setup** — installs a highest-privilege login task (works on battery, no 72-hour timeout, works over Administrator windows like Task Manager and elevated terminals) and also disables Windows 11's `EdgeAutoPanningEnabled` (two-finger edge auto-scrolling).

---

## Quick Start (One-Click Install)

1. Download or clone this repository.
2. Double-click **`Setup.bat`**.
3. Approve the UAC Administrator prompt, type **`1`**, and press Enter.

That's it! The script will:
1. Compile `TouchpadNoEdgeDrag.cs` locally using Windows' built-in `csc.exe` into `%ProgramData%\TouchpadNoEdgeDrag\TouchpadNoEdgeDrag.exe`.
2. Disable Windows 11's native two-finger edge auto-scrolling (`EdgeAutoPanningEnabled = 0`).
3. Register a highest-privilege scheduled task (`TouchpadNoEdgeDrag`) that starts silently on logon (battery-friendly, unlimited runtime).
4. Start it immediately — a shield icon appears in the system tray.

> You can safely delete the downloaded repository folder afterward. To uninstall cleanly at any time, run `Setup.bat` and choose **`2`**.

### System Tray Controls
- **Double-click** the shield tray icon to pause / resume interception (great for A/B testing).
- **Right-click** the tray icon to see the live count of blocked edge-drift events or exit.

---

## How It Works

Windows Precision Touchpad input passes through two layers:
1. **Hardware HID layer**: The touchpad reports raw physical finger coordinates `(X, Y)` and `TipSwitch` state via HID Precision Touchpad reports (`UsagePage = 0x0D`, `Usage = 0x05`).
2. **Kernel layer (`win32kbase.sys`)**: Translates finger motion into `WM_MOUSEMOVE` events — and injects synthetic move events on a timer when your finger lingers at the edge during a drag.

`TouchpadNoEdgeDrag` listens to both simultaneously:
- **Raw Input (`WM_INPUT`) + `hid.dll`**: Reads the true physical finger coordinates directly from the touchpad hardware.
- **Low-level mouse hook (`WH_MOUSE_LL`)**: Inspects `WM_MOUSEMOVE` events before the cursor moves.

Core state machine (`EdgeDragFilter`):
- **Normal usage untouched**: If no drag button is held, no finger is on the touchpad (external mouse), or all fingers are inside the center area, every event passes through immediately.
- **18 ms Edge Latch**: While dragging with a finger in the outer 16% border zone, if no finger moves physically (> ~0.32 mm) for 18 ms, the filter latches and swallows synthetic `WM_MOUSEMOVE` events.
- **One-way bezel ratchet & directional breakout**: While latched, fingertip pressure squish deeper into the bezel is ignored (preventing twitch/drift). Pulling inward toward the center (≥ ~0.57 mm), sliding clearly along the edge (≥ ~1.1 mm), or moving a second finger in the center (for two-finger click-and-drag) immediately unlatches and resumes smooth tracking.

---

## Manual Build & CLI Flags

Compile directly with Windows' built-in .NET Framework 4.x compiler (no Visual Studio or SDK required):

```powershell
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:TouchpadNoEdgeDrag.exe TouchpadNoEdgeDrag.cs
```

Optional CLI flags:
- `TouchpadNoEdgeDrag.exe --self-test` — runs built-in state-machine unit assertions and exits `0` on pass.
- `TouchpadNoEdgeDrag.exe --diag` — writes live raw HID + mouse hook diagnostics to `diag.log` in the same directory for tuning/debugging.

---

## Requirements

- Windows 10 or Windows 11 (64-bit) with a **Windows Precision Touchpad**
- Built-in .NET Framework 4.x (`csc.exe`, pre-installed on Windows 10/11)

---

## License

[MIT](LICENSE)
