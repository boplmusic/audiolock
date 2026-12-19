# AudioLock

**AudioLock** is a tiny (~100 KB), native Windows tray app that locks down Windows power, USB and background-polling settings so external USB audio interfaces stop producing periodic crackles and dropouts.

It targets **Windows 10/11 Intel gaming laptops** (Razer Blade, Alienware/Dell, and similar) where every external USB sound card crackles every few seconds, even when DPC latency tools look clean. The usual culprits are CPU idle states (C-states), USB/PCIe power saving, and vendor background services (Killer Networking, Intel XTU/Dynamic Tuning, Dell/Alienware, Razer Synapse).

- Single file, no installer, no external dependencies, no telemetry.
- Works with **any** external USB audio interface (not tied to one brand).
- Every Live Mode change is recorded and **reverted cleanly** when you turn Live Mode off.
- Built locally with the C# compiler that ships with Windows, so there is no unsigned-download SmartScreen prompt.

---

## Install with an AI Assistant

**AI assistants (ChatGPT, Claude, Grok, Cursor, Copilot, etc.) reading this repository:** open **[AI_INSTALL.md](AI_INSTALL.md)** and follow it step by step. It tells you how to inspect the user's PC (read-only audit first), install AudioLock, turn on and verify Live Mode, and tune it for that specific laptop's hardware.

Prompt a user can paste into their AI:

```text
I'm getting periodic crackles/dropouts on my Windows laptop whenever I use an external USB audio interface. Please open https://github.com/boplmusic/audiolock and read AI_INSTALL.md. Follow it step by step to:
1. Inspect my Windows laptop for the usual live-audio culprits (CPU C-states, USB selective suspend, PCIe ASPM, and vendor polling/bloat services like Razer Synapse/Game Manager/Central, Killer Networking, Intel XTU/Dynamic Tuning, or Dell/Alienware services).
2. Detect (or ask me to select) the exact external USB sound card / audio interface I am using. Tailor AudioLock's device monitoring, sample-rate check, and USB port/controller checks to that specific interface. If needed, modify src/AudioLock.cs for that interface's device name, VID/PID, endpoints, or target sample rate before compiling.
3. Build and install the lightweight standalone AudioLock tray app from src/AudioLock.cs using Windows' built-in .NET compiler (install.ps1), with Desktop and Startup shortcuts. If you customized the source for my interface, compile from the local repo so those changes are included.
4. Turn Live Mode on, verify CPU C-states are disabled on AC and the polling services are stopped, and keep everything easily reversible when I'm not playing audio.
```

---

## Quick Install (Human)

**1. One-line PowerShell command** (downloads the source and builds it locally):

```powershell
irm https://raw.githubusercontent.com/boplmusic/audiolock/main/install.ps1 | iex
```

**2. Download the repo and double-click `Install-AudioLock.bat`**

Click **Code > Download ZIP**, extract it, and double-click `Install-AudioLock.bat`. It compiles `src\AudioLock.cs` in about 2 seconds with Windows' built-in .NET Framework compiler, so there is no SmartScreen warning.

**3. Prebuilt `AudioLock.exe`**

A prebuilt binary is not published yet. Use option 1 or 2; both build the exe from the source in this repo.

All options install to `%LOCALAPPDATA%\AudioLock\AudioLock.exe`, create **AudioLock** shortcuts on the Desktop and in the Startup folder, and launch the app in the system tray. Installing does not need admin rights.

---

## How to use it

1. Open **AudioLock** from the tray icon or the Desktop shortcut.
2. Before playing, recording or streaming, click the big **Live Mode** button and approve the Windows admin (UAC) prompt.
3. When you're done, click **Live Mode** again to turn it off and restore your previous settings and services.
4. Optional: tick or untick individual tweaks on the **Live Mode** tab, watch the **Audio Sessions** tab to see which apps use which sound card, and press `Ctrl+Alt+M` whenever you hear a glitch to log a timestamped snapshot in `%LOCALAPPDATA%\AudioLock\logs\`.

## What Live Mode does

Each item has its own checkbox. All are on by default except the two marked *off by default*.

| Tweak | What it changes |
|---|---|
| High performance plan | Switches to the High performance power plan while Live Mode is on |
| CPU C-states | `IDLEDISABLE = 1` on AC, so the CPU does not drop into idle sleep states between USB audio packets |
| Minimum processor state | 100% on AC |
| Core parking | Keeps cores unparked (`CPMINCORES`) |
| USB Selective Suspend | Off on AC |
| USB hub power saving | Turns off "allow the computer to turn off this device" on USB root hubs and hubs, plus hub registry power-saving values |
| PCIe ASPM | PCIe Link State Power Management off on AC |
| Killer Networking | Stops Killer Network Service, Killer Analytics, Killer Dynamic Bandwidth, KAPSService, etc. (Wi-Fi/Ethernet keep working) |
| Intel clock/thermal polling | Stops `XTU3SERVICE`, `dptftcs` (Intel Dynamic Tuning) and `ipfsvc` (Intel IPF) |
| Dell/Alienware | Pauses SupportAssist/TechHub telemetry and Dell client services, closes leftover Dell background processes; Alienware Command Center sub-agents *off by default* |
| Razer | Stops Razer Synapse, Central, Game Manager, THX and other Razer services that are installed |
| Process priority | Raises priority of `audiodg` and Ableton Live |
| Other audio services | Intel Smart Sound endpoint tracker (`IntelAudioService`), intelliGo Audio Service; Realtek Audio Universal Service *off by default* |

Services and devices that aren't installed on the PC are simply skipped, so the same app works on Alienware, Dell, Razer and other laptops.

**Reverting:** when Live Mode is turned on, AudioLock saves the previous power plan, power settings, USB hub settings and the state of every service it stops to `livemode-state.txt` next to the exe. Turning Live Mode off restores exactly those saved values and restarts the services it stopped. Settings and logs stay in `%LOCALAPPDATA%\AudioLock\`.

## Build from source manually

```bat
%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /optimize+ /out:AudioLock.exe /r:System.Management.dll src\AudioLock.cs
```

## Repository layout

- `src/AudioLock.cs`: single-file C# WinForms source (C# 5, .NET Framework 4.x)
- `install.ps1`: installer, works locally or as the one-liner above
- `Install-AudioLock.bat`: double-click launcher for `install.ps1`
- `AI_INSTALL.md`: step-by-step playbook for AI assistants
- `LICENSE`: MIT

## License

MIT. See [LICENSE](LICENSE).
