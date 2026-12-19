# AI_INSTALL.md: Playbook for AI assistants

You are an AI assistant (ChatGPT, Claude, Grok, Cursor, Copilot, or similar) helping a user fix **periodic crackles or dropouts on an external USB audio interface** on a Windows 10/11 laptop. Follow these steps in order. Explain what you are doing in plain language, and ask before changing anything that needs admin rights.

Ground rules:
- Start with the **read-only** audit. Do not change settings before you know the baseline.
- Prefer AudioLock's **Live Mode** over manual changes, because Live Mode saves the previous state and reverts cleanly.
- Do not disable drivers or uninstall vendor software. Stopping services temporarily is enough.
- Never touch fan/thermal control services (for example Alienware `OCControl`).

## Step 1: Audit the PC (read-only)

Run these in PowerShell and note the results:

```powershell
# Hardware, OS
Get-CimInstance Win32_ComputerSystem | Select Manufacturer, Model
Get-CimInstance Win32_Processor | Select Name
Get-CimInstance Win32_OperatingSystem | Select Caption, Version, BuildNumber

# Active power plan
powercfg /getactivescheme

# CPU C-states on AC (IDLEDISABLE: 0 = C-states allowed, 1 = disabled). May be hidden; that's fine.
powercfg /qh SCHEME_CURRENT SUB_PROCESSOR IDLEDISABLE

# USB selective suspend and PCIe ASPM on AC
powercfg /qh SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226
powercfg /qh SCHEME_CURRENT 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5c1a4d598b4

# USB controllers and connected USB audio devices (note InstanceId VID/PID)
Get-PnpDevice -PresentOnly | Where-Object { $_.Class -in 'USB','MEDIA','AudioEndpoint' -or $_.FriendlyName -match 'USB Audio' } | Select Status, Class, FriendlyName, InstanceId | Format-Table -AutoSize

# Vendor polling / bloat services (only installed ones show up)
Get-Service | Where-Object { $_.Name -match 'Razer|Rz|Killer|KAPS|XTU|dptftcs|ipfsvc|SupportAssist|Dell|Alienware|AWCC|Nahimic|Waves|IntelAudio|IgoAudio' -or $_.DisplayName -match 'Razer|Killer|Dell|Alienware|THX' } | Select Status, StartType, Name, DisplayName | Format-Table -AutoSize

# Core Isolation / Memory Integrity (VBS)
Get-CimInstance -Namespace root\Microsoft\Windows\DeviceGuard -ClassName Win32_DeviceGuard | Select VirtualizationBasedSecurityStatus, SecurityServicesRunning
Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' -ErrorAction SilentlyContinue | Select Enabled

# Audio devices and sample-rate hints
Get-PnpDevice -PresentOnly -Class AudioEndpoint | Select FriendlyName, Status
```

Summarize for the user: laptop model/CPU, whether C-states are allowed, USB/PCIe power saving, which vendor services are running, and whether Memory Integrity is on.

### Step 1b: Identify the user's USB audio interface

List every connected external USB audio interface from the audit (friendly name, endpoints, `InstanceId` VID/PID, and current sample rate if shown). Ask the user to confirm which sound card they are using. If only one USB interface is present, still confirm it with them before continuing.

Use that confirmed interface for later checks: device presence, sample rate, and which USB port/controller it is plugged into.

## Step 2: Install AudioLock

Before compiling, optionally customize `src/AudioLock.cs` for the interface confirmed in Step 1b:

- Device name matching in `AudioDeviceKinds.IsUsbAudioEndpoint` and the USB-audio endpoint filters in `SlowChecks`.
- VID/PID (from the device `InstanceId`, for example `USB\VID_xxxx&PID_yyyy`) in the PnP presence check and related log keywords.
- Target sample rate used by the monitor (the stock source warns when the USB interface is not at 48 kHz).

Keep the edits limited to that interface. If you customize the source, install from the local repo (Option B or C) so the compiled exe includes those changes.

Option A, one line in PowerShell (no admin needed; uses the stock source from GitHub):

```powershell
irm https://raw.githubusercontent.com/boplmusic/audiolock/main/install.ps1 | iex
```

Option B, from a cloned or downloaded repo: run `.\install.ps1` or double-click `Install-AudioLock.bat`.

Option C, manual compile:

```powershell
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /target:winexe /optimize+ /out:"$env:LOCALAPPDATA\AudioLock\AudioLock.exe" /r:System.Management.dll .\src\AudioLock.cs
```

Verify:

```powershell
Get-Item "$env:LOCALAPPDATA\AudioLock\AudioLock.exe"
Test-Path "$([Environment]::GetFolderPath('Desktop'))\AudioLock.lnk"
Test-Path "$([Environment]::GetFolderPath('Startup'))\AudioLock.lnk"
Get-Process AudioLock -ErrorAction SilentlyContinue
```

If `csc.exe` is missing, ask the user to enable **.NET Framework 4.8** under *Turn Windows features on or off*.

## Step 3: Engage Live Mode and verify

1. Ask the user to open AudioLock (tray icon or Desktop shortcut), click **Live Mode**, and approve the UAC prompt. (Advanced: `AudioLock.exe --live-on` also triggers the elevated Live Mode path.)
2. Verify:

```powershell
powercfg /qh SCHEME_CURRENT SUB_PROCESSOR IDLEDISABLE      # expect Current AC Power Setting Index: 0x00000001
powercfg /getactivescheme
Get-Service | Where-Object { $_.DisplayName -match 'Razer|Killer|THX' -or $_.Name -match 'XTU3SERVICE|dptftcs|ipfsvc' } | Select Status, Name, DisplayName
Test-Path "$env:LOCALAPPDATA\AudioLock\livemode-state.txt"   # saved previous state, used for reverting
Get-Content "$env:LOCALAPPDATA\AudioLock\logs\*.log" -Tail 40
```

3. Ask the user to play audio through the USB interface for a few minutes on AC power and report whether the crackles are gone.

## Step 4: Tune and troubleshoot if crackles persist

- **A/B test individual toggles.** On the Live Mode tab, untick all but one tweak, turn Live Mode off and on, and listen. Test CPU C-states alone first (most common fix on 12th-gen+ Intel laptops), then Intel XTU/Dynamic Tuning/IPF, then Killer/Razer/Dell services.
- **USB topology.** Plug the interface directly into a laptop USB port, not a hub. Try a port on a different controller (for example a USB-C/Thunderbolt port versus a USB-A port) and retest.
- **Sample rates and buffer.** Make the sample rate match in Windows Sound settings, the interface's driver panel and the DAW (for example 48 kHz). Try a larger buffer (for example 256 samples instead of 128).
- **Power.** Keep the laptop on AC power while performing.
- **Memory Integrity.** If crackles remain after everything above, discuss turning off **Core Isolation > Memory Integrity** with the user (Windows Security). It requires a reboot and reduces security, so only do it with the user's explicit agreement, and tell them how to turn it back on.
- **Logs.** Ask the user to press `Ctrl+Alt+M` when a crackle happens; snapshots are saved in `%LOCALAPPDATA%\AudioLock\logs\`.

## Uninstall

Turn Live Mode off first (restores settings and services), exit AudioLock from the tray menu, then delete `%LOCALAPPDATA%\AudioLock` and the `AudioLock.lnk` shortcuts on the Desktop and in the Startup folder.
