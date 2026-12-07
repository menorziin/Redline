# Redline

Open-source AMD Adrenalin alternative for Windows: monitoring, fan control, OC/UV, FreeSync and one-click FSR 4 / ML Frame Generation upgrades.

*Alternativa de código aberto ao AMD Adrenalin para Windows: monitoramento, fans, OC/UV, FreeSync e upgrade de FSR 4 e Frame Generation por IA, direto do app.*

> Redline is an independent project and is not affiliated with or endorsed by AMD. AMD, Radeon, Adrenalin and FSR are trademarks of Advanced Micro Devices, Inc.

## Goal

Redline is meant to run with **only the AMD display driver installed** (the "Driver Only" option of the AMD installer), without AMD Software: Adrenalin Edition. It talks to the driver through [ADLX](https://github.com/GPUOpen-LibrariesAndSDKs/ADLX), whose runtime (`amdadlx64.dll`) ships with the driver.

## Roadmap

See [docs/FEATURES.md](docs/FEATURES.md) for the full feature map against Adrenalin and the API behind each feature.

- [x] **Probe**: read-only check of which ADLX features work on the machine
- [ ] Monitoring (clocks, temperatures, power, fans)
- [ ] Fan curve
- [ ] OC/UV, power limit, with re-apply on boot and crash protection
- [ ] Display options (FreeSync, VSR, GPU/integer scaling, color)
- [ ] Graphics features (Anti-Lag, Chill, Boost, RIS, FRTC, RSR, AFMF)
- [ ] FSR: driver ML upscaling / ML Frame Generation upgrade toggles
- [ ] FSR: scan installed games and update FSR DLLs (with backup)
- [ ] Per-game profiles
- [ ] Overlay

## Probe

`redline-probe.exe` lists the GPU, driver versions, tuning support, current metrics, graphics features and per-display options, and saves the result to `redline-probe.txt` next to the executable. It does not change any setting.

Download it from the latest run of the **Build** workflow (Actions tab) and run it. Pass `--no-pause` to skip the final prompt.

## Building

Requirements: Windows, Visual Studio 2022 or newer with the C++ workload, CMake 3.24+.

```
cmake -S . -B build -A x64
cmake --build build --config Release
```

The ADLX SDK is downloaded at configure time (pinned in `cmake/FetchADLX.cmake`) and is not redistributed in this repository; it is covered by AMD's own license agreement.

## License

MIT, see [LICENSE](LICENSE).
