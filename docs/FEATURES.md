# Redline feature map

This document maps what AMD Software: Adrenalin Edition does today (driver 26.x, late 2026) to how Redline can do the same with only the display driver installed. It is the reference for the roadmap: every feature gets an API source, the known caveats and a priority.

Priorities: **P0** core, needed for a first usable release · **P1** expected by most users · **P2** nice to have · **Out** not planned.

## How Redline talks to the driver

Redline uses three layers:

| Layer | What it covers | License / notes |
|---|---|---|
| **ADLX** (`amdadlx64.dll`, ships with the driver) | Global 3D settings, GPU tuning, metrics, display settings, multimedia, FSR upgrade toggles | SDK under AMD's own agreement, fetched at build time, not vendored |
| **ADL** (`atiadlxx.dll`, ships with the driver) | Per-application profiles (the driver's profile database), custom resolutions, Eyefinity, a few settings ADLX does not expose | ADL SDK headers are MIT ([display-library](https://github.com/GPUOpen-LibrariesAndSDKs/display-library)) |
| **Redline's own code** | FSR DLL manager, game scanner, notifications/overlay, metric logging, driver update check, tray service, settings persistence | MIT |

Per-game settings are the key reason for using ADL. In ADLX, the 3D settings are global. Adrenalin's per-game profiles live in the driver's application profile database, which is reached through the `ADL2_ApplicationProfiles_*` API. The driver-level FSR override flags are stored there too, per executable. Community tools have found property names such as `FsrOverride`, `FsrOvr_WListed`, `FsrOvrDLLPath`, `MlfiOverride`, `MfgOverride`/`MfgRatio` and `NrcOverride`. AMD does not document these properties, so Redline must treat them as unstable and check them against each new driver.

## Hardware support

Redline targets RDNA 1 (RX 5000) through RDNA 4 (RX 9000) on the current driver branch. Pre-RDNA GPUs (Vega, Polaris) are on a separate legacy driver branch with limited ADLX support and are not supported.

What each generation gets (driver 26.10.1 or newer):

| Feature | RX 9000 (RDNA 4) | RX 7000 (RDNA 3) | RX 6000 (RDNA 2) | RX 5000 (RDNA 1) |
|---|---|---|---|---|
| ML upscaling (FSR 4.x) | Yes (FP8 model) | Yes (INT8 model, since 26.6.2) | Yes (INT8 model, since 26.10.1) | No |
| ML Frame Generation | Yes (Windows 11) | No | No | No |
| Analytical Frame Generation (FSR 3.1) | Yes | Yes | Yes | Yes |
| Ray Regeneration / Radiance Caching | Yes | No | No | No |
| AFMF | Yes | Yes | Yes | No |
| Tuning, fans, metrics, display | Yes | Yes | Yes | Yes (fewer options) |

Rules for the app:

- **Ask the driver, do not hardcode.** Every ADLX feature exposes `IsSupported`. A feature the driver reports as unsupported is left off the page (a section with nothing left goes too), so a desktop isn't full of laptop-only settings; a driver error is still shown on the feature, with its reason. When AMD enables something on an older generation, Redline picks it up without an update.
- **Hardcode only where the driver cannot answer:**
  - Hidden driver profile properties (MFG ratio, Ray Regeneration and Radiance Caching overrides) have no `IsSupported`, so they are offered on RDNA 4 only.
  - The FSR DLL manager warns that on GPUs without ML support a newer FSR DLL only brings the analytical FSR 3.1.x path, since the FSR API falls back to it automatically.
- Generation is detected from ADLX (`IADLXGPU::ASICFamilyType` and `IADLXGPU3::MicroArchitecture`), with the PCI device ID as fallback.

## Gaming → Graphics

| Feature | Source | Priority | Notes |
|---|---|---|---|
| FSR ML Upscaling upgrade (driver override) | ADLX `IADLX3DFidelityFXSuperResolution` + ADL app profile whitelist | P0 | Upgrade from FSR 3.1: DX12 games with a signed FSR 3.1+ DLL. Vulkan: native FSR 4 since SDK 2.4 / driver 26.10.1, and games already on FSR 4.1.2+ get automatic upgrades to newer ML versions |
| FSR ML Frame Generation upgrade | ADLX `IADLX3DFidelityFXFrameGenUpgrade` (enable + ratio) + ADL app profile | P0 | ADLX 2.0 exposes only the 2x ratio. MFG ratios exist in newer drivers as hidden profile properties. Vulkan: games on FSR FG 4.0.2+ (or Swapchain 4.0.0+) get driver upgrades on RX 9000 |
| FSR DLL updater (per game folder) | Redline: scanner + downloader + backup | P0 | Downloads signed DLLs from official FSR SDK releases. Works without the driver whitelist. Handles both the DX12 and the Vulkan DLLs |
| FSR override library path per game | ADL app profile (`FsrOvrDLLPath`, undocumented) | P2 | Could let the driver load a newer FSR library without touching game files. Needs testing |
| Ray Regeneration / Radiance Caching overrides | ADL app profile (undocumented) | P2 | Hidden in current drivers. Expose once AMD ships them |
| Radeon Anti-Lag (incl. level) | ADLX `IADLX3DAntiLag` / `IADLX3DAntiLag1` | P0 | Anti-Lag 2 is per game and must be integrated by the game. Driver toggle only |
| Radeon Chill (min/max FPS) | ADLX `IADLX3DChill` | P1 | Mutually exclusive with Anti-Lag/Boost: enforce in the UI |
| Radeon Boost (min resolution) | ADLX `IADLX3DBoost` | P1 | |
| Radeon Image Sharpening (games) | ADLX `IADLX3DImageSharpening` | P1 | |
| Image Sharpening (desktop) | ADLX `IADLX3DImageSharpenDesktop` | P2 | |
| Radeon Super Resolution (RSR) | ADLX `IADLX3DRadeonSuperResolution` | P1 | Enabling RSR also turns on GPU scaling |
| AMD Fluid Motion Frames (AFMF) | ADLX `IADLX3DAMDFluidMotionFrames(1)` | P2 / research | **Reportedly does not activate without AMD Software running:** the Adrenalin service signals the game process. A driver-only setup may need Redline to replicate that mechanism, which is unknown |
| Enhanced Sync | ADLX `IADLX3DEnhancedSync` | P1 | |
| Wait for Vertical Refresh | ADLX `IADLX3DWaitForVerticalRefresh` | P1 | |
| Frame Rate Target Control | ADLX `IADLX3DFrameRateTargetControl` | P1 | Known driver issue: with several GPUs, all use the first GPU's value |
| Anti-Aliasing mode/method/level, MLAA | ADLX `IADLX3DAntiAliasing`, `IADLX3DMorphologicalAntiAliasing` | P2 | Mostly useful for old DX9 games |
| Anisotropic Filtering | ADLX `IADLX3DAnisotropicFiltering` | P2 | |
| Tessellation mode/level | ADLX `IADLX3DTessellation` | P2 | |
| Texture Filtering Quality, Surface Format Optimization, OpenGL Triple Buffering, 10-bit pixel format | ADL app profile / registry | P2 | Not in ADLX |
| Reset Shader Cache | ADLX `IADLX3DResetShaderCache` | P1 | |
| HYPR-RX / HYPR-RX Eco | Redline preset | P1 | Not a driver feature, only a bundle of the settings above (Anti-Lag + Boost + RSR/AFMF, Chill for Eco). Implement as built-in presets |
| Per-game profiles | ADL `ADL2_ApplicationProfiles_*` | P1 | Driver quirk: paths are matched in insertion order, so ordering matters. Settings apply to every GPU |
| Game library / detection | Redline: Steam, Epic, GOG, Xbox scan | P1 | Shared with the FSR DLL updater |

## Performance → Tuning

| Feature | Source | Priority | Notes |
|---|---|---|---|
| Presets (Quiet, Balanced, Rage, Turbo, Power Saver) | ADLX `IADLXGPUPresetTuning` | P0 | |
| Auto Undervolt / Auto OC GPU / Auto OC VRAM | ADLX `IADLXGPUAutoTuning` | P0 | Long-running; show progress and allow cancel |
| Manual GPU clock (min/max), voltage | ADLX `IADLXManualGraphicsTuning1/2` | P0 | Older GPUs use per-state tuning (`GetGPUTuningStates`), newer ones min/max frequency + voltage (`IADLXManualGraphicsTuning2`) |
| Manual VRAM clock, memory timing | ADLX `IADLXManualVRAMTuning2` (2_1 for the default clock) | Done | Max memory clock and timing preset on newer GPUs; per-state VRAM tuning on older GPUs (`IADLXManualVRAMTuning1`) is not exposed. Saved in the profile and reapplied like the rest |
| Power limit, TDC limit | ADLX `IADLXManualPowerTuning(1)` | P0 | |
| Fan curve, Zero RPM, min acoustic limit, target/min fan speed | ADLX `IADLXManualFanTuning(1)` | P0 | Fan curve resets after driver resets are a common Adrenalin complaint: Redline should watch for resets and reapply |
| Fan hysteresis | Redline service on top of the ADLX fan curve (`rl_fan_control_tick`) | Done | Not in Adrenalin. The fan follows the curve up at once but slows down only after the GPU cooled by the margin (2 to 10 °C in the app), so a light load doesn't make it spin up and down. The driver has no setting for it, so the service writes the user's curve with a floor at the held speed: never below the user's curve, so the card still speeds up on its own if Redline stops. Confirmed on an RX 9060 XT: a handful of writes while the GPU cools, none while it heats up, no hitch in games. More than 5 curve points could later build on the same control |
| Stress test | ADLX `IADLXGPU3::StartStressTest` | P1 | Done. AMD's test can't be stopped once started, but it stops with the process that started it, so it runs in a helper (`redline-service.exe --stress N`) and Stop ends the helper. The helper keeps the screen on and leaves the outcome in `stress.result`; closing the app doesn't stop the test |
| Tuning profiles (save/load/share) | Redline (JSON) | P0 | |
| Reapply on boot / after driver timeout | Redline tray service + ADLX tuning events | P0 | Reapply automatically, with a "last profile crashed, back to stock" guard |
| Smart Access Memory status/toggle | ADLX `IADLXSmartAccessMemory` | P2 | |
| SmartShift (laptops) | ADLX `IADLXSmartShiftMax/Eco` | Out | Desktop focus |

## Performance → Metrics

| Feature | Source | Priority | Notes |
|---|---|---|---|
| GPU usage, clocks, temps (edge/hotspot/memory/intake), power (TBP), fan RPM, VRAM, voltage | ADLX `IADLXGPUMetrics` (1–3) | P0 | |
| CPU usage, system RAM, SmartShift | ADLX `IADLXSystemMetrics(1)` | P1 | |
| FPS | ADLX `IADLXFPS` / `GetFPSHistory` | P1 | Alternative: PresentMon (MIT) for frame times, 1% lows, latency |
| History graphs + CSV logging | Redline (`GetGPUMetricsHistory` + own logger) | P1 | |
| Game session recording ("benchmark") | Redline: the frame time helper's shared memory (`Local\RedlineFrametime`) read for the whole session, plus GPU and CPU metrics | P1 | Start and stop with a button or shortcut while playing; a summary at the end (average FPS, 1% and 0.1% lows, frame time spikes, average GPU and CPU temperature and power); a history of sessions to compare (undervolt on and off, FSR 4 on and off); CSV export that CapFrameX can read. The Home page's frame time graph today only shows the last ~1000 frames live and keeps nothing |
| In-game metrics overlay | Redline service: topmost click-through window; ADLX for GPU metrics and FPS (`GetCurrentFPS`), Win32 for CPU and RAM | Done | No injection. The user picks the metrics, the corner, a vertical list or a single horizontal line (metrics grouped as FPS, GPU, CPU and RAM with colored names; a top-center position fits it best), its size (70 to 160 % on top of the monitor's scaling) and opacity (30 to 100 %, the whole box, as a layered window), and when it shows: off, in games (a window that fills its monitor and isn't a browser or video player) or always; Print Screen's capture layer and anything run from the Windows folder (Start menu, lock screen) don't count as games. A Ctrl+Alt+key shortcut the user picks in Settings › Shortcuts (Ctrl+Alt+F by default) shows or hides it, anywhere, so games in a window are covered too, through a low-level keyboard hook because games using raw input with RIDEV_NOHOTKEYS block registered hotkeys; not in games run as administrator. Driver FPS confirmed working in a borderless DX12 game (RE Requiem). AMD documents the driver FPS for exclusive fullscreen; whether it reads borderless games is to be confirmed on hardware, with PresentMon-style ETW as the fallback. CPU temperature and power through PawnIO (see below) |
| Real frametime, 1% lows, frametime graph | Redline: `redline-service.exe --monitor`, an elevated helper reading ETW present events (DXGI and D3D9 `Present_Start`, and DxgKrnl `Present_Info`/`PresentHistory` for other APIs; event IDs as listed by PresentMon) into shared memory | Done | ADLX only gives an average FPS. ETW sees every present without touching the game, so it is anti-cheat safe. The helper runs from a scheduled task at logon with the highest privileges, created by the app (Overlay › Frame time measurement, one administrator prompt); the tray service reads the shared memory without elevation. The overlay shows average frame time, 1% low and a graph (its own strip in the list, a mini graph next to FPS in the line), the graph redrawn every 100 ms. DirectX 9 to 12 games are measured by their own present events; Vulkan and OpenGL games by the kernel's (DxgKrnl), which DirectX games are kept off so no frame counts twice. The helper's FPS fills in where the driver's reads nothing |
| In-game panel | Redline app started as `Redline.exe --panel`: a borderless, always-on-top WinUI bar on the right of the game's screen, shown and hidden through the named event `Local\RedlinePanelToggle` set by the service on Ctrl+Alt+R (the key can be changed in Settings › Shortcuts) | Done | Like AMD Software's in-game overlay and the Xbox Game Bar, without injection. Live metrics (driver FPS, GPU usage, temperatures, power, VRAM, CPU temperature and power), graphics (FSR 4, ML frame generation, Anti-Lag, Chill, frame rate target, AFMF, sharpening), overlay mode, layout and size, and the GPU profile: a preset or "My tuning", which is kept in `profile.custom.json` while a preset is in use so switching back brings it again. Esc, Alt+F4, the shortcut or clicking back into the game hides it and gives focus back to the game. The process stays hidden for the next time (instant from the second time on) and exits after 10 minutes unused. Like AMD Software, turning FSR 4 or ML frame generation on or off with a game open says to restart the game (the driver swaps the game's FSR 3.1 DLL when the game loads it), and the frame rate target says it may need one; the panel also tells whether the game in front has the FSR 3.1 DLLs the upgrade needs, checked like the service's game notice. Over a fullscreen game it takes the whole height and is marked fullscreen to the taskbar (`ITaskbarList2::MarkFullscreenWindow`), so the taskbar stays down; over a windowed one it stops above the taskbar. While it has focus the frame time helper keeps measuring the game (it skips Redline's own windows), and its FPS comes from there, since the driver's would be the panel's. The shortcut only opens it over a game, by the same test as the overlay's "Games" mode, and it puts itself away when the game's window closes. The installer ends the hidden process before copying files, since it has no window Restart Manager could ask to close. The game loses focus while it's open (some pause); not over exclusive fullscreen |
| CPU temperature | PawnIO (signed kernel driver by namazso; its signed AMDFamily17 module, families 17h to 1Ah) | Done | Windows gives no CPU temperature to normal programs; Ryzen keeps it behind SMN registers that need a kernel driver. WinRing0 is out: Defender flags it and it opens raw hardware access to anything. PawnIO only runs signed single-purpose modules and is what LibreHardwareMonitor and others moved to. The frame time helper, already elevated, loads the module through PawnIOLib.dll and reads Tctl (SMN 0x59800, decoded as k10temp does) once a second into its shared memory, holding the `Global\Access_PCI` mutex other tools use. Redline ships PawnIO's setup (2.2.0) and the module (0.2.11), unchanged, with their licenses and source links; the app runs the setup silently when the user clicks Install PawnIO. The same module reads the package energy counter (RAPL, MSR 0xC001029B, units from 0xC0010299), as LibreHardwareMonitor does: the helper turns it into watts once a second. Overlay metrics "CPU temperature" and "CPU power", in the CPU group of the line, and a CPU temperature tile on the Dashboard. AMD only for now; Intel would need its own module. Anti-cheat behaviour to be seen |
| Apps using the GPU | ADLX `IADLXApplication` list | P2 | |

## Display

| Feature | Source | Priority | Notes |
|---|---|---|---|
| FreeSync on/off, FreeSync color accuracy | ADLX `IADLXDisplayFreeSync`, `GetFreeSyncColorAccuracy` | P0 | Done |
| Virtual Super Resolution | ADLX `IADLXDisplayVSR` | P1 | |
| GPU scaling, scaling mode, integer scaling | ADLX `IADLXDisplayGPUScaling`, `IADLXDisplayScalingMode`, `IADLXDisplayIntegerScaling` | P1 | The scaling mode and integer scaling only work with GPU scaling on, so they show inside its card while it is |
| Color depth, pixel format | ADLX `IADLXDisplayColorDepth`, `IADLXDisplayPixelFormat` | P1 | Done. Only values the display reports are offered, and changes revert after 15 s unless confirmed |
| Custom color (brightness, contrast, saturation, hue, temperature) | ADLX `IADLXDisplayCustomColor` | P1 | Starts folded, like the advanced settings. Per-game color needs ADL app profiles |
| Gamma, gamut, 3D LUT | ADLX `IADLXDisplayGamma`, `IADLXDisplayGamut`, `IADLXDisplay3DLUT` | P2 | Some calls fail with HDR on |
| Custom resolutions | ADLX `IADLXDisplayCustomResolution` / ADL `CustomizedMode` | P2 | |
| HDCP, display blanking, connectivity experience (DP link), dynamic refresh rate | ADLX display settings | P2 | |
| Eyefinity | ADLX `IADLXSimpleEyefinity` / ADL | P2 | |
| Color deficiency correction | not found in ADLX | Out (for now) | |

## Video

| Feature | Source | Priority | Notes |
|---|---|---|---|
| Video Upscale (sharpness) | ADLX `IADLXVideoUpscale` | P2 | |
| Video Super Resolution | ADLX `IADLXVideoSuperResolution` | P2 | |

## Record & Stream

| Feature | Source | Priority | Notes |
|---|---|---|---|
| Recording, Instant Replay, streaming, screenshots, AV1/HEVC/AVC | AMF encoder SDK (MIT) | Out | Large scope, and OBS already covers it well. Revisit later; a minimal Instant Replay on AMF would be the only candidate |
| AMD Noise Suppression | — | Out | |

## System

| Feature | Source | Priority | Notes |
|---|---|---|---|
| GPU/driver info, VBIOS, PCIe link | ADLX `IADLXGPU(1–3)` | P0 | Already in `redline-probe` |
| Driver update check | Redline: compare installed version with AMD's release list | P1 | Offer a "Driver Only" install hint; optional block of Windows Update driver replacement |
| Hotkeys | Redline | P1 | Always Ctrl+Alt plus a key the user picks; keys that type something with AltGr on the user's layout are refused. Overlay (Ctrl+Alt+F by default) and in-game panel (Ctrl+Alt+R) done, both in Settings › Shortcuts and refusing each other's key; profiles and FSR still to do |
| Notifications ("FSR 4 available") | Redline service: foreground-window hook, FidelityFX DLLs next to the game's exe, topmost click-through window | Done | Replaces the Adrenalin in-game popup, which is drawn by the AMD Software overlay, not by the driver. Nothing is injected and the game's memory is never opened, so anti-cheat has nothing to object to. Says "available", not "active": confirming the upgrade would mean reading the game's module list. Not shown over exclusive fullscreen |
| Import/export of all settings | Redline (JSON) | P1 | |
| Multi-Plane Overlay toggle | Registry | P2 | Common fix for flicker/stutter |
| AMD Chat, AI Bundle, Link | — | Out | Not GPU control |
| Bug report tool | — | Out | Link to AMD's tool instead |

## Driver-only results

First `redline-probe` run on a driver-only install (RX 9060 XT, driver 26.11.2, December 2026):

- ADLX initializes normally. Every tuning feature reports as supported (presets, auto tuning, manual GFX/VRAM/fan/power).
- Anti-Lag, Chill, Boost, Image Sharpening, Enhanced Sync, FRTC, AFMF and both FSR ML upgrade toggles report as supported.
- Radeon Super Resolution fails with `ADLX_FAIL`. It is not yet clear whether that comes from the missing AMD Software or from the driver on RDNA 4. The driver's registry key marks the RSR component as present (`radeon_superresolution_ui_component_na = false`), but no RSR setting is stored anywhere under the driver or AMD keys, so AMD Software may be what creates them. Next step: install AMD Software once, open it, and compare.
- Integer scaling reports as not supported, which is expected while GPU scaling is off.
- **The ML FSR upscaling upgrade works with no AMD Software installed.** Turning it on from Redline's Graphics page upgraded Resident Evil 9, which shipped an older FSR 4 version, to the driver's version.
- `AMDSoftwareVersion` still returns the package version (26.11.2), so the field cannot be used to tell whether AMD Software is installed.

## Driver-only caveats to verify with `redline-probe`

- Whether the ML FSR upscaling/FG upgrades work with no AMD Software process running.
- AFMF activation without AMD Software (reportedly broken; see above).
- Which ADLX calls return `ADLX_NOT_SUPPORTED` only because the UI component is missing.
- Settings persistence across reboots and driver timeouts (tuning is known to reset).

## Prior art

| Project | What it does | Use in Redline |
|---|---|---|
| [RadeonTuner](https://github.com/dumbie/RadeonTuner) | Lightweight Adrenalin alternative for driver-only installs, uses ADLX + ADL | **No license**, so its code cannot be copied or adapted. Read its notes on driver quirks only; all Redline code is written independently |
| AMD GPU Profile Manager | Edits the driver profile database, FSR whitelisting | Reference for the profile-database approach |
| OptiScaler | Upscaler/FG wrapper for unsupported games | Out of scope (injection). Could be detected and reported |
| DLSS Swapper | DLL swapping, including FSR | Reference for the game scanner UX. Check its license before reusing anything |
| PresentMon | Frame time capture | Candidate dependency for FPS/latency metrics (MIT) |

## Milestones

1. **Probe** (done): capability report under driver-only install.
2. **Core app**: WinUI 3 shell, tray service, monitoring, presets, auto/manual tuning, fan curve, power limit, profiles, reapply-on-boot.
3. **Graphics & display**: global 3D settings, HYPR-RX-style presets, FreeSync/VSR/scaling/color.
4. **FSR**: driver toggles, game scanner, DLL updater with backup, launch notifications.
5. **Per-game profiles** through ADL application profiles.
6. **Polish**: hotkeys, metric logging, driver update check, overlay.

## Updates

| Feature | Source | Priority | Notes |
|---|---|---|---|
| In-app updater | GitHub Releases API (`releases/latest`) | Done | Only published releases: drafts, pre-releases and Actions builds are never offered. Checks at most once a day when the app opens (can be turned off) or on demand in Settings. The installed app downloads the setup, verifies it against `SHA256SUMS.txt` published with the release, runs it with `/SILENT /UPDATE=1` (which restarts the service and the app, not elevated) and quits |
