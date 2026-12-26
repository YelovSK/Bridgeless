# Disclaimer
This entire repo is 100% vibe-coded. Initially, I simply wanted to control my Hue lights on my desktop, so I asked Claude to build a simple tray app. However, I realized it should be possible to replicate Hue Sync as well, even when connected only via Bluetooth. It works so well on my end that I decided to open-source it, just in case someone might want to try it out.

# Bridgeless

A Windows tray app for controlling Philips Hue lights over Bluetooth, without a Hue Bridge. It can also make the lights follow the colors on your screen, like Hue Sync, at around 10 ms latency.

Built and tested with two Hue Play light bars on Windows 11.

> Not affiliated with or endorsed by Signify or Philips. Philips and Hue are trademarks of their respective owners; they're used here only to describe which lights this app works with.

## Features

- **Tray flyout** with two modes:
  - **Manual**: per-light on/off, brightness, and a White (color temperature) / Color mode. "Control together" puts all lights on one card.
  - **Screen**: lights follow the screen's average color. Each light can follow the left half, right half or the whole screen, and has an Identify button that blinks it. With several monitors, you pick which one to follow (the main one by default).
- **Tray icon** shows the lights' current colors.
- **Start with Windows** option in the tray menu.

## Setup

1. In the Hue app, make each light discoverable (Settings → Voice assistants → Amazon Alexa / Google Home → Make visible).
2. Pair it in Windows: Settings → Bluetooth & devices → Add device.
3. Start the app. It picks up paired Hue lights; use "Rescan lights" in the tray menu after pairing new ones.

## Building

Requires the .NET 10 SDK and Windows 11. The app is published with Native AOT, which needs the Visual Studio C++ build tools.

```powershell
dotnet publish src/Bridgeless -c Release -r win-x64
```

To build it and install it for yourself, run `install.ps1` instead. It copies the app to `%LocalAppData%\Programs\Bridgeless`, adds a Start menu shortcut, and starts it. Run it again to update.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

## How it works

**Talking to the lights.** Bridgeless Hue lights expose a Bluetooth LE GATT service (`932c32bd-0000-…`) with one characteristic per setting: power, brightness, color temperature (mireds) and color (CIE xy). There's also a combined control characteristic (`932c32bd-0007-…`) that takes all of them plus a transition time in one write, using a format from the [HueBLE](https://github.com/flip-dots/HueBLE) project. The app sends every change through it, with no transition, so lights react instantly. It uses the built-in Windows Bluetooth APIs, with no extra Bluetooth library. Writes are coalesced: at most one is in flight per light, and a newer state replaces the waiting one, so dragging a slider never floods the light.

**Screen sync pipeline:**

1. **Capture**: DirectX Desktop Duplication, called through [Vortice](https://github.com/amerkoleci/Vortice.Windows). The GPU shrinks the screen to 1/32 of its size before it's copied back, so reading it is cheap. The capture waits for the next desktop update, so a change is picked up almost immediately.
2. **Pacing**: each light runs its own loop and only asks for a frame once its last write is confirmed, so it gets the freshest frame it can take and Bluetooth is never overloaded. Lights waiting at the same time share one capture.
3. **Color**: averages each zone, ignoring near-black pixels, then boosts saturation, since raw screen averages come out muddy. Brightness follows how bright the zone is, scaled by the Screen mode brightness slider.
4. **Skip small changes**: a light only gets a write when its color or brightness moved noticeably since what it was last *sent*, so a static screen generates no traffic.
5. **Send**: power, brightness, xy color and a zero transition time go out in one combined write.
6. **Fast connection**: by default Windows keeps the Bluetooth link in a power-saving mode, at ~240 ms per write. The app asks Windows for a throughput-optimized connection (a 15 ms connection interval), which brings writes down to ~25 ms.

In Screen mode the flyout shows live stats: captures per second, writes per second, write times and the negotiated connection interval.

## Settings

Stored in `%LocalAppData%\Bridgeless`, one small file per setting. "Start with Windows" is a value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
