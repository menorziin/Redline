# profile.json

The app writes the user's tuning profile to `%APPDATA%\Redline\profile.json`. `redline-service` applies it at logon and again whenever the GPU drops back to factory settings, for example after a driver timeout, sleep or a driver update. Both read it through `rl_profile_apply` in `redline_core.dll`, so the format has a single parser.

```json
{
  "version": 1,
  "gpu": 0,
  "apply_on_startup": true,
  "tuning": {
    "preset": null,
    "power_limit": 10,
    "gfx": { "min_mhz": 500, "max_mhz": 3300, "voltage_mv": 1150 },
    "vram": { "max_mhz": 2600, "timing": "fast" },
    "fan": {
      "zero_rpm": true,
      "curve": [
        { "temp": 40, "speed": 30 },
        { "temp": 55, "speed": 40 },
        { "temp": 65, "speed": 55 },
        { "temp": 75, "speed": 75 },
        { "temp": 85, "speed": 100 }
      ],
      "hysteresis": 5
    }
  }
}
```

Rules:

- Applying a profile first resets tuning to factory settings, then applies what the file contains. Anything left out (for example a fan curve the user turned off) goes back to stock.
- The app writes only values that differ from stock. Fans stay on the driver's automatic control unless the profile has a `fan.curve`.
- Every section under `tuning` is optional. Only the sections that are present are applied.
- `preset` is one of `power_saver`, `quiet`, `balanced`, `turbo` or `rage`. Presets and manual tuning are mutually exclusive in the driver, so a profile with a preset applies only the preset.
- `fan.curve` must have exactly as many points as the driver reports (usually 5).
- `fan.hysteresis` (1 to 15 °C, optional, only with a `fan.curve`) makes the fan slow down only after the GPU has cooled by that much. The driver has no such setting, so `redline-service` runs it: once a second it reads the hotspot temperature and, while the fan is held, writes the curve with no point below the held speed. That curve is never below the user's, so if the service stops the fan still follows the temperature up; the service puts the plain curve back when it exits. It never writes while tuning is at factory settings (after a driver reset, or when the crash guard skipped the profile).
- `power_limit` is the percentage offset shown by the driver, not watts.
- `gfx` values are written exactly as the driver takes them. On older GPUs they are absolute clocks and voltage. On RDNA 3/4 the driver exposes offsets instead: on the RX 9060 XT, `max_mhz` is a −500 to +1000 MHz offset, `voltage_mv` a −200 to 0 mV offset, and there is no minimum clock. Each field is optional.
- `vram.max_mhz` is the highest memory clock as the driver takes it (absolute on the GPUs seen so far, an offset if the driver reports a range below zero). `vram.timing` is the memory timing preset: `default`, `fast`, `fast_2`, `automatic`, `level_1` or `level_2`; which ones exist depends on the GPU. Both are optional, and only values that differ from stock are written. The timing is set before the clock.

## Crash guard

Before applying the profile at logon, the service writes `apply.pending` next to the profile and deletes it after 90 seconds. If the file is still there at the next logon, the last apply most likely crashed or hung the machine. In that case the service skips applying, leaves the GPU at stock settings and notifies the user.
