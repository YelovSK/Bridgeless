# PhilipsBT

A Windows tray app for controlling Philips Hue lights over Bluetooth, without a Hue Bridge. It can also make the lights follow the colors on your screen, like Hue Sync, at around 10 ms latency.

Built and tested with two Hue Play light bars on Windows 11.

## Features

- **Tray flyout**: click the tray icon for per-light on/off, brightness, and a White (color temperature) / Color mode.
- **Sync lights**: control all lights from one card.
- **Match screen colors**: lights follow the screen's average color. Each light can follow the left half, right half or the whole screen, and has an Identify button that blinks it.
- **Tray icon** shows the lights' current colors.
- **Start with Windows** option in the tray menu.

## Setup

1. In the Hue app, make each light discoverable (Settings → Voice assistants → Amazon Alexa / Google Home → Make visible).
2. Pair it in Windows: Settings → Bluetooth & devices → Add device.
3. Start the app. It picks up paired Hue lights; use "Rescan lights" in the tray menu after pairing new ones.

## Building

Requires the .NET 10 SDK and Windows 11. The app is published with Native AOT, which needs the Visual Studio C++ build tools. If publishing fails with `'vswhere.exe' is not recognized`, add the Visual Studio installer folder to `PATH` first:

```powershell
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
dotnet publish -c Release -r win-x64
```

The output in `bin\Release\net10.0-windows10.0.22621.0\win-x64\publish` is the exe plus three native DLLs that Avalonia needs next to it.

## How it works

**Talking to the lights.** Bridgeless Hue lights expose a Bluetooth LE GATT service (`932c32bd-0000-…`) with one characteristic per setting: power, brightness, color temperature (mireds) and color (CIE xy). The app uses the built-in Windows Bluetooth APIs, with no extra Bluetooth library. Writes are coalesced: each setting has at most one write in flight, and newer values replace the waiting one, so dragging a slider never floods the light.

**Screen sync pipeline:**

1. **Capture**: DirectX Desktop Duplication via [ScreenCapture.NET](https://github.com/DarthAffe/ScreenCapture.NET). The GPU shrinks the screen to ~64 px wide before it's copied back, so a capture takes about 1 ms. On a still screen the call waits for the next desktop update, so a change is picked up almost immediately.
2. **Pacing**: a 5 ms tick checks whether any light is free, meaning it has no write waiting for confirmation. Only then does it capture, so every light gets the freshest frame it can take and Bluetooth is never overloaded.
3. **Color**: averages each zone, ignoring near-black pixels, then boosts saturation, since raw screen averages come out muddy. Brightness follows how bright the zone is, scaled by the sync brightness slider.
4. **Skip small changes**: a light only gets a write when its color or brightness moved noticeably since what it was last *sent*, so a static screen generates no traffic.
5. **Send**: power, brightness, xy color and a zero transition time go out in one write to the combined control characteristic (`932c32bd-0007-…`), whose format comes from the [HueBLE](https://github.com/flip-dots/HueBLE) project.
6. **Fast connection**: by default Windows keeps the Bluetooth link in a power-saving mode, at ~240 ms per write. While screen sync runs, the app asks Windows for a throughput-optimized connection (a 15 ms connection interval), which brings writes down to ~25 ms.

The flyout shows live stats while screen sync runs: captures per second, writes per second, write times and the negotiated connection interval.

## Settings

Stored in `%LocalAppData%\PhilipsBT`, one small file per setting. "Start with Windows" is a value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
