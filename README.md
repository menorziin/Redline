# Redline

Open-source AMD Adrenalin alternative for Windows: monitoring, fan control, OC/UV, FreeSync and one-click FSR 4 / ML Frame Generation upgrades.

*Alternativa de código aberto ao AMD Adrenalin para Windows: monitoramento, fans, OC/UV, FreeSync e upgrade de FSR 4 e Frame Generation por IA, direto do app.*

> Redline is an independent project and is not affiliated with or endorsed by AMD. AMD, Radeon, Adrenalin and FSR are trademarks of Advanced Micro Devices, Inc.

## Goal

Redline is meant to run with **only the AMD display driver installed** (the "Driver Only" option of the AMD installer), without AMD Software: Adrenalin Edition. It talks to the driver through [ADLX](https://github.com/GPUOpen-LibrariesAndSDKs/ADLX), whose runtime (`amdadlx64.dll`) ships with the driver.

## Roadmap

See [docs/FEATURES.md](docs/FEATURES.md) for the full feature map against Adrenalin and the API behind each feature.

- [x] **Probe**: read-only check of which ADLX features work on the machine
- [x] Monitoring (clocks, temperatures, power, fans)
- [x] Fan curve and Zero RPM
- [x] Presets, clocks/voltage, power limit, with re-apply on boot/driver reset and crash protection
- [x] Driver stress test
- [x] VRAM tuning (max memory clock, memory timing)
- [ ] Auto OC/UV
- [x] Display options (FreeSync, VSR, GPU/integer scaling, color depth, pixel format, custom color, HDCP)
- [x] Graphics features (Anti-Lag, Chill, Boost, RIS, FRTC, RSR, AFMF)
- [x] FSR: driver ML upscaling / ML Frame Generation upgrade toggles
- [x] English and Brazilian Portuguese, light and dark theme
- [ ] FSR: scan installed games and update FSR DLLs (with backup)
- [ ] Per-game profiles
- [x] Real frametime, 1% lows and a frametime graph in the overlay (DirectX, Vulkan and OpenGL games)
- [x] CPU temperature through the PawnIO driver (optional; AMD Ryzen)
- [x] Fan hysteresis, so the fan doesn't keep spinning up and down
- [x] In-game panel with quick settings (Ctrl+Alt+R)
- [ ] Record game sessions: FPS, 1% and 0.1% lows and frame times, with a summary, history and CSV export
- [x] FSR 4 notice when a game that supports it starts
- [x] Updates from inside the app (Settings › Updates)
- [x] Performance overlay with the metrics you pick (FPS, GPU, VRAM, CPU, RAM)

## Components

| Component | What it is |
|---|---|
| `Redline.exe` | The app (WinUI 3, .NET 10). Monitoring, graphics, display, tuning and settings. English and Brazilian Portuguese, light and dark theme |
| `redline-service.exe` | Tray process that applies your profile at logon and reapplies it after driver resets |
| `redline_core.dll` | Native core with a C API over ADLX, shared by the app and the service |
| `redline-probe.exe` | Read-only capability report |

## Download

Get `Redline-<version>-setup.exe` from [Releases](https://github.com/menorziin/Redline/releases). It installs for your user by default and can install for all users. After that, Redline updates itself from **Settings › Updates**.

Development builds of every commit are on the **Build** workflow (Actions tab).

Redline is not code-signed yet, so Windows SmartScreen may say *"Windows protected your PC"* the first time. Click **More info → Run anyway**. *O Redline ainda não é assinado: se o Windows mostrar "O Windows protegeu o computador", clique em **Mais informações → Executar assim mesmo**.*

You need the AMD display driver installed; AMD Software: Adrenalin Edition is not needed. Windows 10 or 11, 64-bit.

## Probe

`redline-probe.exe` lists the GPU, driver versions, tuning support, current metrics, graphics features and per-display options, and saves the result to `redline-probe.txt` next to the executable. It does not change any setting.

Download it from the latest run of the **Build** workflow (Actions tab) and run it. Pass `--no-pause` to skip the final prompt.

## Building

Requirements: Windows, Visual Studio 2022 or newer with the C++ workload, CMake 3.24+, .NET 10 SDK, and Inno Setup 6 for the installer.

```
cmake -S . -B build -A x64
cmake --build build --config Release
dotnet publish src/app/Redline.App.csproj -c Release -r win-x64 --self-contained -p:Platform=x64 -o out/app
```

Copy `redline_core.dll`, `redline-service.exe` and `redline-probe.exe` from `build/bin/Release` next to `Redline.exe`. CI does the same and then builds the zip and `installer/redline.iss`.

The ADLX SDK is downloaded at configure time (pinned in `cmake/FetchADLX.cmake`) and is not redistributed in this repository; it is covered by AMD's own license agreement.

## License

MIT, see [LICENSE](LICENSE).
