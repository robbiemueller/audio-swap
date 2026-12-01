# AudioSwap

A tiny (~15 KB) Windows tray app that switches your default sound output with one click.

Got earbuds and speakers plugged in? Instead of taskbar → sound settings → pick device, just click the tray icon.

## Usage

- **Left-click** the tray icon: switch to the next device in your hot-swap list.
- **Right-click**:
  - **Switch to**: jump straight to any active output device (current one is checked).
  - **Left-click swaps between...**: tick the devices you want left-click to rotate through. None ticked = cycle through all.
  - **Start with Windows**: launch automatically at sign-in.
  - **Windows sound settings**, **Exit**.

The icon shows headphones or a speaker depending on the active device, and the tooltip shows its name. It also follows changes made elsewhere in Windows.

To keep the icon always visible, drag it out of the **^** overflow onto the taskbar (or Settings → Personalization → Taskbar → Other system tray icons → AudioSwap: On).

## Install

Download `AudioSwap.exe` from [Releases](../../releases), put it somewhere permanent, and run it.

## Build

No SDK needed. Uses the C# compiler that ships with Windows (.NET Framework 4.x):

```powershell
.\build.ps1
```

## How it works

Lists output devices with the Windows Core Audio API (`IMMDeviceEnumerator`) and sets the default for all roles (console, multimedia, communications) via `IPolicyConfig`, the same interface Windows' own sound settings uses.

Your hot-swap selection is saved in `%APPDATA%\AudioSwap\hotswap.txt`.
