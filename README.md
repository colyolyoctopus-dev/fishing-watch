# Fishing Watch

<img src="FishingWatch.png" width="108" alt="Fishing Watch bobber logo">

**[☕ Support Fishing Watch on Ko-fi](https://ko-fi.com/darksiderdev)** · Optional tips. Fishing Watch is free.

## Features

- Detect bobber splashes using OGG, WAV, or MP3 reference clips.
- Capture WoW audio separately on supported Windows versions, or choose a playback device.
- Toggle a bite chime and monitor audio level, match scores, and detections.
- Tune match sensitivity or learn a splash from game-only capture; learned splashes are saved and used right away.
- Optionally use a Better Fishing binding for reel-in and recast with humanlike, jittered timing.
- Pause automatically when WoW loses focus, reconnect capture after audio glitches, and take timed session breaks.
- Settings are saved between runs; automatic hotkeys always start off.

Fishing Watch is a free, portable Windows app that listens for the World of Warcraft bobber splash. It was built for WoW Forever and can listen to the game separately from music, videos, and voice chat on supported Windows versions.

**[Download Fishing Watch for Windows x64](https://github.com/colyolyoctopus-dev/fishing-watch/releases/latest)**

## Screenshots

**Fishing Watch v1.1.0** with the bite chime on and automatic hotkeys off.

![Fishing Watch main window with the bite chime on and automatic hotkeys off](fishing-watch-v1.1.0.png)

**Detection demo** with an example audio level, match score, and one detected bite.

![Listener activity example showing audio at minus 24 dBFS, a 92 percent best match, and one detection](fishing-watch-detection-demo.png)

## Get started

1. Download **Fishing-Watch-v1.2.1-Windows-x64.zip**, extract it, and open **FishingListener.exe**. Install the [.NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0) if it is missing.
2. Click **Add audio clips** and load a short recording of the bite sound. The app accepts OGG, WAV, and MP3. The ZIP contains no game audio. For WoW Forever, see the [FishBite sound playlist](https://www.wowhead.com/forever/sound=3355/fishbite) for the four bite variants.
3. Open WoW, select **World of Warcraft only** under **Playback device**, and click **Start listening**. Game-only capture requires Windows build 20348 or later. If that option is unavailable, select the speakers or headset playing the game. **Capture process** defaults to **Auto (known WoW processes)**; pick a running process from the dropdown if Auto misses your client.
4. Fish normally with hotkey mode off. Watch the audio level, best match, and detection count to see whether the app is hearing and recognizing the bite.

## How detection works

Fishing Watch compares incoming audio with the clips you supply. It looks at how the sound’s loudness and frequency balance change over time. The **Required match** setting controls how closely a sound must match a reference. A higher threshold reduces false detections but can miss quieter or less similar bites.

**Fishing Watch can miss bites or mistake a similar sound for one.** Game-only capture filters out other apps, while in-game ambience and effects can still affect the result. If the audio meter moves but bites go unrecognized, try a clip from your own setup. In game-only mode, click **Learn last splash** immediately after a bite. The clip is saved as a WAV under `%AppData%\FishingWatch\clips` (or a `clips` folder next to the executable in portable mode) and is added to the live matcher without restarting. Learning is skipped if the recent audio includes a key press.

Official, learned, and added clips are scored together and the highest score is compared to **Required match**. Optional **Log match scores** (off by default) writes the recent scores to `match-scores.log` in the settings folder to help you tune the threshold.

## Optional hotkey mode

**Better Fishing is required for the supported automatic cast-and-reel setup.** Install [Better Fishing from CurseForge](https://www.curseforge.com/wow/addons/better-fishing) and configure its one-key fishing binding. Confirm the key casts and reels in when you press it manually in WoW, then select that same key in Fishing Watch. Detection-only mode works without the addon.

Fishing Watch starts in detection-only mode. The optional hotkey mode sends your assigned key to a focused WoW window and has configurable recast and missed-cast retry timing. A detected bite waits 150–400 ms, then holds the key for 40–90 ms; recast and retry delays are jittered. **Blizzard prohibits unauthorized gameplay automation.** Review its policy before enabling this mode. [Blizzard End User License Agreement](https://www.blizzard.com/en-us/legal/simple/bfbbb648-bcc6-4b78-a5c7-e2fe20c135df/blizzard-end-user-license-agreement)

## Unattended use

- WoW must stay the focused window. Fishing Watch never steals focus. If focus is lost, hotkeys pause, the chime plays, and recast and retry timers freeze until you return.
- If audio capture stops (device change, audio glitch, or a WoW restart), the app retries with backoff and looks up the game process again. Five failed recoveries or five failed key presses in a row stop the session and play the chime.
- **Session cap (min)** defaults to 45 (0 turns it off). In hotkey mode, key sending then pauses for a random 5–15 minute break.

## Settings

Settings are saved to `%AppData%\FishingWatch\settings.json`. Check **Portable settings** to keep `settings.json` next to the executable instead (or drop a `portable` file in that folder). **Enable automatic hotkeys** always starts off.

## Build from source

The source in this repository targets `net10.0-windows` and needs the .NET 10 SDK. On Windows x64:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -o publish
```

Official game audio is not included. Copy `FishBite.ogg` and `FishingBobber_ver2_*.ogg` next to the project before publishing if you want the bundled clips and **Play test splash**.

## Feedback

If you report a missed bite or a false detection, include your WoW edition, Windows version, capture mode, and the match score you saw. [Open an issue](https://github.com/colyolyoctopus-dev/fishing-watch/issues/new).

Fishing Watch is an independent project and is unaffiliated with Blizzard Entertainment.

## Community

[Elitepvpers WoW Tools & Macros forum](https://www.elitepvpers.com/forum/wow-exploits-hacks-tools-macros/)

## Support

[![Support on Ko-fi](https://img.shields.io/badge/Ko--fi-Tip%20the%20dev-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/darksiderdev)

Fishing Watch is free and stays free. Tips are optional and unlock nothing. The **Tip on Ko-fi** link in the app's activity panel only opens [ko-fi.com/darksiderdev](https://ko-fi.com/darksiderdev) in your browser when you click it; the app makes no network calls and has no telemetry.
