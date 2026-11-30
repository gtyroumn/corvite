# Corvite

[Русский](README.md) · [Українська](README.uk.md) · [English](README.en.md)

Corvite is a Windows 11 tool for tuning a PC for games. It goes through Windows settings, network, memory, background services, the CPU power settings and the graphics card, shows how risky each change is, and applies only the ones you tick. The original state is saved first, so any change can be undone. On NVIDIA cards it can overclock (power limit, core and memory offsets) and find a stable core offset for you; for everything that needs BIOS or a vendor tool it has reference tables for your exact CPU, GPU and RAM. A built-in benchmark measures FPS before and after a change, so you can see whether it helped.

MIT licence. The interface is in Russian, Ukrainian and English.

## Install
Download `Corvite-Setup.exe` (or the portable zip) from [Releases](https://github.com/gtyroumn/corvite/releases) and run it. You need Windows 11 x64 and administrator rights.

The exe is not code-signed, so SmartScreen will probably show "Windows protected your PC". Click "More info" → "Run anyway". The installer asks for a folder, a language and whether to add a desktop shortcut; the app then shows up in Settings → Apps like any other program. The portable zip just needs unpacking: run `Corvite.exe` as administrator.

## First start
You are asked whether this is a desktop or a laptop (Corvite suggests one based on the battery and case type). On a laptop the overclocking ranges are roughly halved and the risk zones start earlier. You can switch later.

Before anything is changed, the current value of every setting is written to `%ProgramData%\Corvite\Backups\baseline.json`. When a newer Corvite version adds settings, their original values are appended to the same file on the next start; existing entries are never overwritten. Before the first apply of a session Corvite also asks Windows for a restore point (Windows allows one per 24 hours, so this sometimes silently does nothing).

## Using it
Pick a tab on the left and tick or move what you want. Nothing is written yet: changes are only highlighted, and the bar at the bottom counts them. Every row has an (i) hint with what it does to FPS, latency, stability and temperature. Sliders are coloured green, yellow and red; red values need an extra confirmation. Press "Apply" to write the changes, or "Discard" to drop them. Rows that need a restart say so.

What the tabs contain:
- Overview: live temperatures, the four profiles, the estimated FPS gain and risk, Corvi, the protection settings and the backup.
- Clocks: detected CPU, GPU, RAM and board with live clocks, load and temperatures.
- Benchmark: before/after FPS measurement (see below).
- Windows: Game Mode, Game DVR, hardware GPU scheduling, fullscreen optimisations, timer resolution, visual effects, Ultimate Performance plan, game process priority.
- CPU: core parking, minimum processor state, boost mode, energy performance preference, and the CPU tuning guide.
- GPU: NVIDIA power limit, core/memory offsets and efficiency mode, driver profile settings (power mode, low latency, shader cache), what currently limits the card, the clock scanner and the GPU tuning guide.
- Memory & disk: standby list cleaning during games, SysMain, TRIM, temp-file cleanup, Fast Startup.
- RAM timings: DDR4/DDR5 reference tables.
- Network: Nagle, network throttling, TCP auto-tuning, DNS.
- Background: telemetry, pausing Windows Update and indexing during games, notifications, closing background apps, limiting background CPU priority.

A grey "unavailable" row means the setting does not apply to this machine, for example GPU offsets on a laptop whose driver blocks them. "Needs driver" means it would need a signed kernel driver, which Corvite does not use. "Not for X3D" appears on dual-CCD Ryzen X3D chips, explained below.

## Profiles
Four presets set many values at once: Default (your original values), Safe (low-risk Windows tweaks, no overclocking), Gaming and Maximum. GPU overclocks in Gaming and Maximum are taken from the card's row in the GPU table, the same numbers the guide shows. If your card is not in the table, or it is a laptop GPU, profiles leave the GPU alone and you set it by hand. Game priority never goes above High: Realtime makes games stutter because it starves input, audio and the driver.

Export and Import on the Overview save all values to a file and load them back, for example on another PC. Imported values appear as pending, and nothing is applied until you press Apply.

## Undo
- Discard drops changes that are not applied yet.
- History (header button) lists every apply in this session; you can go back to any point.
- "Restore original settings" on the Overview puts back everything from `baseline.json`, also after a restart.
- The uninstaller offers to restore the original settings before removing the app. `%ProgramData%\Corvite` (backup, logs, settings) is left for you to delete.

If something goes wrong, the log is `%ProgramData%\Corvite\Logs\corvite.log`.

## Protection
The watchdog undoes changes that push the hardware: GPU power limit, offsets and clock cap, CPU boost mode, energy preference and minimum processor state. Windows settings like Game Mode have nothing to do with heat and are not touched. Two things trigger it:
- Temperature, three readings in a row. The CPU limit is the processor's own Tjmax from the database minus 3 °C, so a Ryzen 7000 at 95 °C or a Core i9 at 100 °C is not treated as overheating. The GPU limit is the "GPU rollback temperature" setting (88 °C by default); the GPU hot spot limit is 105 °C.
- Windows logging a graphics driver reset (Display 4101) or an NVIDIA driver error after a GPU overclock. Hardware errors from WHEA-Logger are reported, since CPU and RAM overclocks live in BIOS and cannot be rolled back from Windows.

If the PC crashed or the driver reset after a GPU overclock in the previous session, the Overview tells you on the next start.

## Benchmark
The Benchmark tab measures real frame times with Intel's [PresentMon](https://github.com/GameTechDev/PresentMon), which reads them from Windows event tracing. Nothing is injected into the game, so anti-cheat is not involved. Start the game, stand somewhere repeatable (or run its built-in benchmark), capture run A, apply the changes you want to test, then capture run B in the same spot. You get average FPS, 1 % and 0.1 % lows, 99th-percentile frame time, GPU busy and a frame-time chart. The verdict compares the difference with the run's own noise, so a 1 % "gain" within normal variation is reported as no difference. Then keep the changes or undo the last apply from the same page.

Release builds include PresentMon. For a build from source, put the PresentMon console exe next to `Corvite.exe` or into `%ProgramData%\Corvite\Tools`.

## During a game
A game is detected as a fullscreen foreground window that stays for about six seconds (browsers, video players and the like are ignored). Depending on what you enabled, Corvite then raises the game's priority, closes programs from `%ProgramData%\Corvite\kill-list.txt` (created on the first game, one process name per line, `#` comments a line out), lowers the priority of other background programs, pauses Windows Update and Search indexing, turns off notifications, cleans temp files and clears the standby memory list when it grows. All of it is reverted when the game exits. If Corvite itself is closed or crashes mid-game, the next start restores services and notifications.

## Corvi
The Corvi button in the header opens an offline advisor. It runs on fixed rules, not a language model, and sends nothing anywhere. It can pick settings for a game or a genre (shooters, MOBA, third-person and so on), explain any setting and how far it is safe to go, find a setting and jump to its tab, list what you have changed, and explain profile risks. Its suggestions never enter the red zone, never touch locked settings, and only suggest a GPU overclock for cards in the database (the Safe column). Suggested values are set as pending for you to check. It answers in the language you write in. The game list (`games.json`, 182 games) is refreshed from this repository at start, so new games do not need an app update; you can also add your own.

## Overclocking

| Hardware | What Corvite does |
|---|---|
| NVIDIA GeForce GTX 1060 and newer | Writes power limit, core/memory offsets and efficiency mode itself through NVML, and the driver profile through NVAPI. Shows what limits the card and can scan for a stable core offset. The overclock resets on reboot; driver profile settings stay until you change them back. |
| AMD Radeon RX 570 / Vega and newer | Guide with values, plus a button that opens AMD Software. |
| AMD Ryzen 1000+, Intel Core 9th gen+ | Boost mode and energy preference through Windows power settings; voltages, power limits and Curve Optimizer through the guide (BIOS, Ryzen Master, Intel XTU). |
| Intel graphics | Not supported. |

CPU voltage, power limits and multipliers can only be written with a signed kernel driver, and anti-cheat systems flag those, so Corvite does not write them. AMD's ADLX SDK is not used because its licence does not fit an MIT project.

**Clock scanner (NVIDIA).** Start a game, then press "Start scan" on the GPU tab. Corvite raises the core offset by 15 MHz for every 60 seconds the GPU spends under real load, and stops at the first driver reset or NVIDIA error, or at the card's Maximum value from the table plus 30 MHz. It suggests the last good step minus 30 MHz, puts it on the slider, and you apply it like any other change. A crash during the scan only resets the offset.

**Efficiency mode (NVIDIA).** Caps the GPU clock a set percentage below its maximum boost. The card then runs at a lower voltage, with less power, heat and fan noise, for a few percent of FPS.

**What limits the card.** While the GPU tab is open it shows clock, load, temperature, power and the current limit (power, temperature or voltage), with a hint about what would actually help.

**Ryzen X3D with two CCDs** (7900X3D, 7950X3D, 9900X3D, 9950X3D). AMD's chipset driver keeps games on the V-Cache CCD by parking the other one, and it needs the Balanced plan to do that. On these CPUs Corvite does not offer the Ultimate Performance plan or "disable core parking", and the Overview reminds you to keep the AMD chipset driver and Xbox Game Bar installed.

### Tuning guides
The CPU and GPU tabs have a collapsible guide. It detects your model (or you pick a socket or series and a model) and shows specs, a Safe / Gaming / Maximum table with concrete values, where to set each one (BIOS, Ryzen Master, Intel XTU, NVIDIA Control Panel, AMD Software, MSI Afterburner), step-by-step instructions and model notes such as X3D or Intel 13th/14th gen specifics. A button opens the installed vendor tool or its official page; only intel.com, amd.com and nvidia.com links are opened.

The database has 172 processors (`Data/cpus.json`) and 69 desktop graphics cards (`Data/gpus.json`). Values are derived from specs (TDP, PPT, Tjmax, board power) and rounded down; they are a starting point, not measurements of your chip. Start from Safe, change one thing at a time, and check stability and temperatures in between.

### RAM timings
For DDR4 and DDR5 the tab shows speed and timing tables matched to your platform, with the BIOS path to each setting. Pick your memory chip (17 Samsung, SK hynix and Micron revisions) or let the part number suggest one; Thaiphoon Burner (linked via Softpedia, the author's site is gone) can identify it. Nothing is applied: timings are entered in BIOS. The numbers come from public guides ([ozgk/ddr4-oc-guide](https://github.com/ozgk/ddr4-oc-guide), webpcdesigns [DDR4](https://webpcdesigns.com/blog/ddr4-overclocking-guide) and [DDR5](https://webpcdesigns.com/blog/ddr5-overclocking-guide)). Where they disagree, the chip is marked "little data".

## Sensors
LibreHardwareMonitor provides temperatures, clocks, load and power. Some systems or antivirus programs block its CPU driver; the CPU temperature then falls back to the ACPI thermal zone (missing on some laptops) or shows "—". Load and memory usage still work.

## Updates
At start Corvite checks GitHub for a newer release once and shows a banner with a link if there is one. To turn this off, set `"CheckUpdates": false` in `%ProgramData%\Corvite\config.json`. Updating is manual: download the new `Corvite-Setup.exe` and run it.

## Command line
- `--dry-run`: everything works and is calculated, but nothing is written to the system.
- `--demo`: try the interface on six demo hardware configurations (switch on the Clocks tab).
- `--restore-baseline`: silently restore all settings from `baseline.json`.
- `--uninstall`: open the uninstaller (this is what Settings → Apps runs).
- `--install --dry-run`, `--uninstall --dry-run`: look at the installer or uninstaller without writing anything.

## Building
You need Windows 11 and the .NET 8 SDK.
```
dotnet build Corvite.sln -c Release
dotnet test Corvite.sln -c Release
```
The app requires administrator rights (plain `dotnet run` from a normal console fails with error 740):
```
Start-Process "src\Corvite.App\bin\Release\net8.0-windows10.0.22000.0\Corvite.exe" -Verb RunAs
```
GitHub Actions builds and tests every push (`build` workflow). Pushing a tag like `v1.0` runs the `release` workflow, which bundles PresentMon and publishes `Corvite-Setup.exe` and the portable zip.

Projects:
- `src/Corvite.Core`: settings catalogue, profiles and risk maths, Corvi, and the data files (`Data/*.json`: games, RAM timings and chips, CPUs, GPUs, demo hardware). Never touches the system.
- `src/Corvite.Hardware`: hardware detection (WMI) and sensors (LibreHardwareMonitor).
- `src/Corvite.Tweaks`: the code that changes Windows (registry, services, power API, network, NVML, NVAPI), the backup, undo, game session, stability log, benchmark and clock scanner.
- `src/Corvite.App`: the WPF app, theme, translations (`Resources/Strings*.resx`) and installer.
- `src/Corvite.Tests`: unit tests for profiles, risk zones, CPU detection and benchmark maths.

Third-party components and their licences: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Disclaimer
Changing system settings and overclocking is at your own risk: it raises temperatures and can cause crashes. The FPS gain on the Overview is an estimate; use the Benchmark tab for real numbers. Corvite does not install drivers, does not bypass Windows protection, and downloads nothing except the update check and the game list.
