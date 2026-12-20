# Version 1.5.1 — Key Bindings

Open Settings > Key Bindings, click Bind beside an action, and press a keyboard shortcut or a wheel/controller button. Press Escape to cancel. Clear removes a binding. Radio requests, speech, edit mode, visibility and individual overlays can all be assigned. Keyboard bindings work globally when Windows allows registration. Conflicts show beside the action. Defaults remain Ctrl+Alt+F8 for Radio Check and Ctrl+Alt+F9 for visibility.

Controller input uses Windows joystick buttons 1–32, with up to 16 controller slots. It fires on a new press, not a held button. Axis and POV binding are not included. Recheck assignments after USB/device ordering changes. Devices not exposed through Windows joystick input can use manufacturer software to map a button to a keyboard shortcut. Real wheel presses and global hotkey delivery require testing outside the sandbox. Bindings are shared across simulator profiles and included in JSON import/export.
# Version 1.5

Race Strategy shows the last five completed laps, their clean/interrupted markers, measured fuel and VE, and a pit comparison. Pit projections use the timing line as a proxy, not the physical pit entry. Race Engineer has Radio Check (Ctrl+Alt+F8 if available), Strategy Update, Car Condition, pit acknowledgement, quiet mode, and replay of recent radio calls. Map the keyboard shortcut through wheel software if supported.

Post-stop feedback looks at clean laps. LMU possible-spin calls use a heuristic based on yaw and sideways movement. These thresholds require live gameplay tuning. Banter is optional. The radio timeline is session memory, with replay timestamped as an old call.

# Version 1.4 changes

Overheat-only radio replaces cold-tire warnings. LMU presets use the user-selected thresholds: Hypercar/LMP2 90–100 C, LMGT3/GTE 100–110 C, Wet 60–75 C. These are configurable estimates. Class presets and a compound override are available in Race Strategy. Disable presets to use the profile hot threshold.

Overheating must persist eight seconds, grouped affected wheels speak once, and cooling five degrees below the threshold rearms the incident. Wheel-specific damage calls, pit-entry briefings, personal-best encouragement and sufficient-consumption messages use available telemetry. English female voice remains selected through Race Engineer.

Pending telemetry-dependent refinements: confirmed fresh-tire calls, authoritative final-lap calls, exact repair time and fuel-fill instructions. No game telemetry validation was performed for this update.

# TofuRace Engineer 1.4

Windows x64 racing overlays with separate LMU, AC, ACC and AMS2 workspaces. Developed by TofuCheers.

## Run

1. Install the current **Windows Desktop Runtime x64 for .NET 10** from [Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
2. Run `Setup/TofuRace-Setup.exe` and launch **TofuRace Engineer** from Start, or extract the complete `Portable` directory and run `TofuRace.exe` in it. Keep the executable, DLL and runtime configuration together. The binaries are unsigned.
3. Select your simulator in **Settings > Game**. Use borderless-windowed mode. For LMU: Enable the game's external plugins setting and restart LMU if you changed it. No extra plugin installation is needed. Enter a driving session.
4. In **Overlays**, enable the panels you want. In **Layout Editor**, enable edit mode, drag the panels onto the desired monitor and resize using the bottom-right corner. Disable edit mode for click-through.
5. Use **Ctrl+Alt+F9** for all overlays. The app tries **Ctrl+Alt+F10** if F9 cannot register. The dashboard shows the active shortcut or reports that Windows rejected it. **Show overlays** works from the dashboard independently of the hotkey.
6. Check **Dashboard → Simulation mode** to view sample data with the game closed. Simulation is marked in the status and every overlay, and starts disabled on every application launch.

The setup is per Windows user. It adds a Start menu shortcut and an uninstall entry in Windows Installed Apps. Uninstall leaves settings and recordings for reuse. It can also leave its own setup executable in the install folder because Windows can lock an executing installer. Portable operation keeps the app files where you extracted them. Settings, saved maps, error logs and optional recordings are under `%LOCALAPPDATA%\TofuRace` in both modes.

## New in 1.3: simulator workspaces and car detection

Choose **Settings > Game**. Each simulator keeps its own car profiles, strategy inputs, overlay layout and saved presets. Switching releases the previous adapter and clears its derived data. Unsupported overlays and related controls are hidden. English female voice selection remains shared.

**Race Strategy > Automatically detect my car** uses the live model name and class. Unknown models get a separate profile with zero consumption until measured or manually configured. LMU has Hypercar, LMP2 and LMGT3 class presets and example car profiles. Exact model names preserve variants and mod cars; the menu is not an exhaustive licensed car database. Choosing a manual profile disables automatic selection. Simulation never creates or overwrites real car profiles. VE is offered only for LMU Hypercar profiles.

Tire radio behavior was replaced by the overheat-only rules described for version 1.4 above.

| Simulator | Implemented adapter and features | Limitations |
|---|---|---|
| LMU | Existing native adapter; all original overlays, car detection, Hypercar VE | Field availability varies; see LMU details below |
| Assetto Corsa | Native player inputs, fuel, tires, model detection, strategy and radio | No opponent standings, map or radar; manual remaining race time |
| ACC | Native player inputs, raw fuel, temperatures/pressures, model detection, strategy and radio | No broadcasting adapter yet; no opponent standings/map/radar; wear unavailable; manual remaining time |
| Automobilista 2 | Native SDK v14 player and participant telemetry, standings, estimated relative gaps, recorded map, tires, fuel and inputs | No radar until orientation is validated; no native gap-to-leader/interval in this adapter; private sessions may hide opponents |

AMS2 setup: **Options > System > Shared Memory > Project CARS 2**. SDK offsets were generated against the installed `Support/SharedMemory/AMS2_SharedMemoryExampleApp/SharedMemory.h` (version 14, 20700 bytes); headers are not redistributed. Odd sequence values are rejected while the publisher writes. Timed-session milliseconds convert to seconds. The adapter follows the viewed participant; use the player driving view, not spectator mode. Additional-lap and lap-count race rules need manual strategy input when not represented by the time estimate.

AC/ACC setup: enter Drive. No extra plugin is installed. Both games use `acpmf_physics`, `acpmf_graphics`, `acpmf_static`, but have distinct graphics layouts; only the selected game's process is accepted. Run only one Assetto title at a time. The adapter validates the common v1.x prefix and reads stable double-copied pages. Reference: [AC shared-memory specification](https://www.assettocorsamods.net/threads/doc-shared-memory-reference.58/), and the Kunos v1.8.12 ACC shared-memory layout reproduced by [CppAccSharedMemory](https://github.com/SolusDev-sys/CppAccSharedMemory). AC tire readings are core temperatures; LMU uses surface average, and AMS2 uses its native temperature field. Do not transfer thresholds blindly between games.

ACC fuel is intentionally labeled **units** until its mass/volume semantics can be checked against the installed game's HUD. Manual amounts, consumption and capacity must use that same unit. AC/ACC session-best pedal reference is unavailable because this adapter does not expose reliable lap-distance coordinates. Live graphs and trail-braking markers still work.

Automobilista 1 and other unspecified racing games are not supported in this release. The adapter interface permits later additions. **New adapters were tested with binary fixtures and Windows named mappings, not live gameplay; no feature parity or in-game validation is claimed.**

## Strategy and layouts

### Driver Inputs and race radio

- The LMU adapter reverses its lateral projection to match the left/right directions confirmed in gameplay. This applies to radar and voice calls.
- Pit exit gives one merge reminder per pit visit, using the native exiting state or the pit-lane transition. Damage calls use changes in native dents, detached parts, flats and wheel damage. Other cars must expose physics telemetry and be close ahead for a damage call.
- In **Practice**, optional **T** markers indicate an estimated trail-brake release while turning, and **G** markers show estimated throttle pickup while steering after braking. The graph marks pedal patterns, not driving quality or optimal inputs.

- Enable **Overlays → Driver Inputs**. **Race** shows the normalized steering-wheel animation, brake and throttle bars, speed and gear. **Practice** adds the last six seconds of pedal traces. To see session-best pedal reference at the current circuit distance, complete a valid fastest lap after entering a session, with enough samples and no pit transit. The reference is session-local.
- Under **Race Engineer**, enable speech and use **Preview voice**. The list is filtered to standard installed Windows SAPI desktop voices that advertise female gender and English. If the list is empty, install a compatible English desktop voice and reopen the application. Text alerts work without speech.
- The **Race** voice preset prioritizes side contact, fast rear closing, hazards, flags, track-limit events and important pit calls. **Engineer** adds pass summaries, multiclass traffic and routine strategy. Urgent alerts can replace current speech. Lower-priority calls can be skipped while speech is busy.
- Spotter validates side overlap over multiple frames and waits for a stable clear. A same-class pass can include a position when the timing order of the pair also changes. Slow-car, closing speed and multiclass calls are derived from geometry and velocity. Online updates, limited available cars, different car lengths and nearby lanes can affect call timing.
- Track-limit step increases are sourced from the native counter when the game declares a track-limits scale. The separate track-edge advisory uses the SDK's approximate path width and accelerating exit state. It does not detect the exact legal boundary or penalty decision. Turn off the advisory from **Race Engineer** if desired. Local yellow reports that a sector has a yellow; it does not infer which corner is affected.

Select one of the class or car profiles, or add a profile. Enter your fallback lap time, liters per lap, percentage points of VE per lap and tank capacity. The initial lap-time fallback is **71 s**. Consumption defaults are blank until entered or measured. The first partial lap and pit laps are excluded, and up to five complete laps feed each rolling average. A timed race uses LMU's remaining time when available. Turn off the live-clock toggle to work with the manual duration presets or a custom duration.

Pit windows are expressed in estimated laps from now. The calculation uses constant pace, the projected flag lap, a reserve and a full refill of the applicable resource at each stop. The limiting resource can change between the current stint and refilled stints. A two-tire change adds half of the configured four-tire allowance. Pit time loss, extra traffic, safety car pace and tire degradation can change the actual plan. The race finish estimate does not predict where the leader will cross the line.

Click **Settings → Export settings** to back up profiles and layouts. Presets contain the current enabled overlays, positions and appearance. The app repositions fully off-screen overlays on an available display.

## Telemetry compatibility

The x64 ABI was generated against the Studio 397 SDK installed alongside LMU **1.4.2.0**, Steam build **25661166**, under `Support/SharedMemoryInterface`. The SDK header itself is absent from this package. `Source/tools/Layout.cpp` computes offsets from your own installed header when an ABI check is needed. Read the SDK layout before regenerating after an LMU update. The parser also depends on field units and semantics.

The adapter opens native `LMU_Data` read-only and follows the native shared-memory lock protocol. It polls at about **20 Hz**, copies while holding the lock briefly, and processes the copied frame off the UI thread. A copy is skipped when LMU owns the lock. Scoring and physics have separate update cadences. Sessions that do not advance can be marked idle after five seconds. The app needs no RaceControl login, network API, game-file edit or DLL injection.

| Data | Handling |
|---|---|
| Track, session, scoring positions, driver, class, lap counts and times | Native scoring and available class identifiers |
| Gap to leader and interval | Native scoring values with lap deficits |
| Relative row gaps | Estimated from wrapped lap distance and reference pace; the player header can show native ahead/behind fields when populated |
| Car number | Displayed when the scoring name includes a recognizable `#number` |
| Team name | Omitted because this adapter has no verified dedicated team field |
| Pit state and flag | Native pit states and player-row blue indication when reported. Remote pit state can lag |
| Fuel | Player telemetry in liters when capacity and value are valid; optional manual fallback |
| Virtual energy | Native Hypercar field expected as a normalized fraction; the app converts to percent and rejects out-of-range values. The unit and car-by-car availability still need a live HUD comparison. Unavailable Hypercar readings use the labeled manual fallback; VE is hidden for other classes |
| Tires | Player's four wheels, average surface temperature converted from Kelvin, kPa, raw SDK wear as percent, front/rear compound and flat/detached indicators. Raw wear is displayed without inferring grip or tire life |
| Map | Learns a full clean lap and its start/finish, then records the pit route from a pit transit. Live dots use the positions LMU publishes, including coarse scoring fallback |
| Radar | Draws only cars with physics coordinates and a valid player orientation; excludes large altitude differences. Remote-car availability and orientation need gameplay validation |
| Recording | Opt-in live JSONL snapshots at one sample/second. Sample-mode telemetry is excluded from recording |
| Engineer | Local rules, cooldown and optional Windows SAPI speech. A future integration interface is included |

Public reference material: [native shared memory notes](https://github.com/TinyPedal/pyLMUSharedMemory), [game settings and native mapping release notes](https://github.com/Swizzjack/lmu-pitwall/releases/tag/v1.2.0) and [Studio 397's note on public APIs](https://lemansultimate.com/community-update-november-2026/).

## Build and test

Open `Source/TofuRace.sln` in Visual Studio 2026 with **.NET desktop development** and the .NET 10 SDK. From `Source`, the standard CLI equivalents are

```powershell
dotnet build TofuRace.sln -c Release
dotnet run --project tests/TofuRace.Tests.csproj -c Release
dotnet publish TofuRace.csproj -c Release -r win-x64 --self-contained false -o release-sdk
```

The packaged binaries were built on Windows using the installed Roslyn compiler, MSVC x64 and the .NET 10 Desktop Runtime with no downloaded packages. On a host with the same tools, `pwsh -File tools/build-local.ps1` compiles the WPF app and runs the test harness, and `tools\package-native.cmd` creates the native launcher and setup executable. If needed, point the build script at your installed runtime patch with `-DesktopVersion`. `tools\layout.cmd` expects the path to the LMU SDK folder and an installed Visual Studio 2022 Build Tools C++ toolchain.

Tests additionally cover per-game persistence, all three LMU class detections, tire-alert timing, AC/ACC binary decoding and process gating, AMS2 ABI/units/version rejection/sequence freshness. Tests cover strategy, the limiting resource, lap consumption, timing wrap, radar projection, native ABI decoding, named Windows shared-memory lock/connection/reconnection and JSON settings round-trip. The WPF smoke test checks startup, simulation, transparent/topmost overlay creation, the click-through window style, hide behavior and shutdown. `TofuRace.exe --smoke` writes `smoke.txt` next to the portable program when the directory is writable. `TofuRace.exe --probe` waits up to 30 seconds for a player snapshot and writes `probe.txt` there.

### Gameplay and desktop checks still needed

- For AC, ACC and AMS2, compare steering, gear, pedals, fuel, tire temperatures and pressures with the live HUD. Check car changes, pit transitions, pause/replay exclusion and game restart. Validate AMS2 standings/map with real opponents.
- Compare player fuel and Hypercar VE with LMU's HUD, then verify a full clean lap and a pit refill.
- Check relative time and position on a multiclass grid, plus live map and radar orientation with a known car on each side.
- Test overlay click-through against an actual borderless LMU window, drag between monitors with different DPI settings, verify hotkey delivery, and repeat across disconnect/restart.
- Try a long session and watch CPU, RAM, and radar smoothness. WPF uses a compact drawing surface and the Desktop Window Manager for composition. Hardware acceleration for every transparent pane was not validated.
- Test Windows SAPI with the chosen voice, and perform a normal setup/install/uninstall on the target Windows user account. Payload extraction was verified separately from per-user installation.


