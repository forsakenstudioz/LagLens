# LagLens

**Find out why your online game lags: the internet, or your PC.** LagLens is a small Windows tray app that watches your connection every second (your router, your internet, and the server of whatever game you play) *and* your PC (CPU, memory, graphics card, temperatures, FPS and stutters), and explains problems in plain words: *"yours is 2.3%, it should be under 0.5%, that's Poor, and here's the likely cause."* For every laggy moment of a game it tells you whether the network or the PC was to blame.

It keeps measuring when the internet is down, so you can see exactly when it dropped and whether it was your PC, your router or your provider. One click makes a report file you can give to ChatGPT, Claude or Gemini for a second opinion.

## What it measures

| | How |
|---|---|
| Ping to your router | ICMP ping every second to the default gateway: shows Wi-Fi / cable / router problems |
| Internet ping and packet loss | Ping every second to 1.1.1.1 and 8.8.8.8 |
| Game server ping | Found from the game's own traffic, pinged every second (or the last router in front of it, if the server ignores ping) |
| Game freezes | Gaps of ≥250 ms in the data arriving from the game server while your PC kept sending, measured from packet timestamps (works even when the server ignores ping) |
| PC hitches | Gaps in what the game on your PC sends: the game/PC stalled, not the network |
| Jitter, spikes, bufferbloat | From the ping series, compared with how busy the line was |
| DNS | A real DNS query to your DNS server every 30 s |
| Internet drops | ≥3 s with no internet, with the cause: PC lost its link / router stopped answering / provider down |
| Traffic per app | Download and upload of every program, with where it connected to |
| Route | Traceroute to the game server, repeated during each match |
| Connection | Ethernet link speed, or Wi-Fi signal, band and channel |
| PC | CPU load and busiest core, CPU speed (throttling), memory, graphics card load, VRAM and temperature, disk response, battery / plugged in, screen refresh rate, apps using the CPU |
| Frames | FPS, frame times, stutters and VSync/tearing, from the game's own DirectX "Present" events (the PresentMon / FrameView method) |
| Keyboard, mouse, controller | On a test page: added wait from USB polling, real report rate (measured in a mouse test area), late reports, switches that double-press by themselves, keys held together, and a keyboard-vs-mouse comparison (Raw Input + USB descriptors) |
| Network or PC? | Every second of play is classed as a network problem (freeze, lost or slow ping, no internet), a PC problem (stutter, PC hitch, FPS drop) or both |

Games are recognised by name (THE FINALS, VALORANT, CS2, Dota 2, Fortnite, Apex Legends, PUBG, League of Legends, Rainbow Six Siege, Overwatch 2, Rocket League, GTA V, Call of Duty, Marvel Rivals, Roblox, Tarkov, Destiny 2, Rust and more), and any other online game is detected from its traffic (steady two-way UDP to one server while a full-screen app runs). For anything else (offline games, games in a small window, Minecraft Java), press **Add my game** on the *Game sessions* page or in *Settings* and pick the running app: LagLens then always treats it as a game.

## Safe with anti-cheat

LagLens never opens, reads or injects into a game process, installs no driver and draws no overlay. It uses only what Windows already provides: ICMP pings, adapter counters, and the built-in **Microsoft-Windows-Kernel-Network** event trace (ETW), the same data Resource Monitor shows. Process names come from a Toolhelp snapshot, the foreground window from the window manager; no handle to the game is ever opened.

The *Keyboard and mouse* page listens through Windows' Raw Input API only while it is open, and stops when a game starts. It installs no keyboard hook, injects no input, and never stores or shows which keys were pressed.

## Modes and resource use

Switch modes in *Settings* or the tray menu. Measured on a Ryzen 7 5800H laptop with the dashboard closed:

| Mode | What it measures | CPU | Memory |
|---|---|---|---|
| Light | network + CPU/RAM every 5 s | 0.8% of one core | ~21 MB |
| Standard (default) | + GPU, temperatures, disk, per-app CPU every 2 s, FPS while a game runs | 1.2% of one core | ~23 MB |
| Detailed | everything every second, FPS for any full-screen app | 1.5% of one core | ~20 MB |

The recorder only stores numbers. All charts live in the dashboard window, which uses no graphics-card time and is removed from memory when you close it (optionally automatically when a game starts). The sidebar shows how much memory LagLens and the window use. The exe is deliberately not compressed: compressed, Windows would unpack its code into private memory (~79 MB instead of ~23 MB).

## Phone app (Android)

`phone/` is a small Android app (60 KB, no libraries), built as `dist\LagLens-Phone.apk` next to `LagLens.exe`. A switch at the top picks what it shows:

- **My PC**: LagLens on your phone while you play: the verdict, live ping chart, game server, lag cause, PC load and FPS, the latest keyboard and mouse test results, plus the phone's Wi-Fi signal and latency to the PC. It vibrates when the internet drops or the game freezes.
- **This phone**: checks the phone's own Wi-Fi, no PC needed. Every second it pings the router (the Wi-Fi link) and 1.1.1.1 / 8.8.8.8 (the internet), looks up a name every 5 s, and reads the signal and link speed. It shows the same "yours / should be / verdict" tiles as the PC (internet ping, jitter, packet loss, router ping, signal, DNS), a ping chart and a signal chart, and splits every laggy second into **Wi-Fi** (the router ping went bad too) or **internet line** (only the internet went bad). Drops, disconnects, spikes and weak signal are listed with times. Pings use Android's unprivileged ICMP sockets (no root). While measuring, the Wi-Fi is kept in low-latency mode so the phone's power saving doesn't add fake delay. Nothing is saved or sent anywhere.

To link the PC:

1. Install `LagLens-Phone.apk` on the phone (copy it over, or open `http://<PC address>:47620/app` in the phone's browser: the APK is also built into LagLens.exe).
2. On the PC: *Settings → Phone app → Let my phone see LagLens*, then *New PIN*.
3. Open the app on the same Wi-Fi: it finds the PC by itself; enter the PIN.

It works whether Windows calls the network Public or Private: the firewall rule lets in only devices on the PC's own subnet, and only paired phones get any data (the PC keeps just a hash of each phone's token). Build with Gradle (`phone/`, AGP 8.9, JDK 17); the phone's measuring logic (`PhoneData.java`) is plain Java.

## Install

Run `LagLens.exe`. It asks for administrator rights once, installs itself into `C:\Program Files\LagLens`, adds a Start-menu shortcut and an entry in *Apps & features*, and registers a Task Scheduler task so it starts with Windows, elevated, without a prompt at every sign-in. Then it lives in the tray: the icon's colour is the current verdict.

- Click the tray icon to open the dashboard. Close it to free its memory; monitoring continues. To update, run the newer LagLens.exe: it replaces the installed copy and restarts it.
- Without administrator rights it can run in *limited mode*: ping, loss, router and DNS work; game servers, freezes and per-app traffic don't.
- Uninstall from *Apps & features* or *Settings → Uninstall*.

## Dashboard

- **Now**: the verdict, the numbers with what they should be, live ping (with the "good" limits drawn) and traffic, the game you're playing and its server, a PC strip, apps using the internet.
- **PC**: processor, memory, graphics card, temperatures and FPS, with the same plain verdicts and charts.
- **Keyboard and mouse**: a test pad with verdicts for each device. Software can't see the delay inside a device (switch, debounce, wireless); the comparison test shows how much slower the keyboard is than the mouse. The press-to-screen total is an estimate from your last game's FPS and screen refresh rate.
- **Game sessions**: every game you played: what caused the lag (network or PC), servers, ping, loss, freezes, the route to the server, PC load and FPS, other apps that were downloading, and what LagLens thinks went wrong.
- **History**: 1 hour to 30 days, with drops and their causes.
- **Apps**: data used per program and where it connected.
- **AI report**: one Markdown file (verdict, findings, setup, servers, routes, a minute-by-minute timeline, and definitions) plus the question to ask the AI.

## Privacy

Everything is stored on your PC in `%LOCALAPPDATA%\LagLens` (second-by-second data for 14 days by default, one-minute summaries for a year). Optionally (on by default, can be turned off in Settings) LagLens asks ipinfo.io / ipwho.is for the location and owner of game servers and the name of your internet provider. Reports never contain your public IP address or Wi-Fi name.

## Build

Requires the .NET 10 SDK on Windows.

```powershell
.\publish.ps1          # → dist\LagLens.exe (single file, self-contained, ~104 MB, includes the phone APK if phone\dist has one)
```

Developer switches (`LagLens.exe …`):

| Switch | Does |
|---|---|
| `--portable --limited` | run in place without installing or elevating |
| `--data DIR` | use another data folder |
| `--selftest [--seconds N]` | check pings, DNS, Wi-Fi, process names, traceroute and (as admin) the ETW session → `selftest.txt` |
| `--selftest-game` | run simulated game traffic through the game tracker → `selftest-game.txt` |
| `--selftest-input` | check the keyboard/mouse maths and list the input devices → `selftest-input.txt` |
| `--selftest --frames-exe APP` | (as admin) also trace the frames of APP and print FPS / stutters per second |
| `--phone-pin 123456` | with `--data`: use a fixed pairing PIN (for testing the phone app) |
| `--demo --data DIR` | fill DIR with three days of made-up data |
| `--make-report FILE [--range 24h\|7d] [--session ID]` | write an AI report without opening the app |
| `--screenshot FILE --page NAME [--scroll PX]` | open the dashboard, save a PNG, exit |

Charts use [uPlot](https://github.com/leeoniya/uPlot) (MIT License, © Leon Sorokin), bundled in `web/`.
