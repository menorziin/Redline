// Fan hysteresis (rl_fan_control_tick): the driver takes only a fan curve,
// which the GPU's firmware follows on its own, with no way to say "wait
// before slowing down". So redline-service calls this once a second and,
// while the GPU cools, writes the user's curve with a floor at the speed
// to hold (fan_hysteresis.h). That curve is never below the user's, so if
// Redline stops the fan still speeds up with the temperature.

#include "redline/redline.h"

#include <windows.h>

#include <cstdlib>
#include <filesystem>
#include <string>
#include <system_error>
#include <vector>

#include "fan_control.h"
#include "fan_hysteresis.h"
#include "log.h"
#include "profile.h"

namespace fs = std::filesystem;

namespace {

// Changes smaller than this aren't worth a write to the driver.
constexpr int32_t kStepPct = 2;
// At most one write in this long.
constexpr ULONGLONG kWriteEveryMs = 3000;
// After the profile changes, whoever wrote it applies it first.
constexpr ULONGLONG kSettleMs = 10000;

struct Controller {
    std::wstring path;
    fs::file_time_type mtime{};
    bool haveFile = false;
    ULONGLONG changedAt = 0;

    bool enabled = false;
    bool failed = false; // a write failed: wait for the profile to change
    int32_t gpu = 0;
    std::vector<rl_fan_point> curve;
    int32_t marginC = 0;

    redline::FanHysteresis hysteresis;
    int32_t written = 0; // floor in the driver's curve, 0 = the plain curve
    ULONGLONG lastWrite = 0;
};

Controller g_fan;

void reload(const fs::path& path)
{
    g_fan.enabled = false;
    g_fan.failed = false;
    g_fan.curve.clear();
    g_fan.hysteresis.reset();
    g_fan.written = 0; // a new profile is applied with the plain curve
    if (!g_fan.haveFile)
        return;
    redline::Profile p;
    if (redline::loadProfile(path.c_str(), p) != RL_OK)
        return;
    // A preset replaces manual tuning, so its fan curve isn't in use.
    if (p.preset || !p.fan || p.fan->curve.empty() || !p.fan->hysteresisC)
        return;
    g_fan.enabled = true;
    g_fan.gpu = p.gpu;
    g_fan.curve = p.fan->curve;
    g_fan.marginC = *p.fan->hysteresisC;
    redline::log(RL_LOG_INFO, "fan control: hysteresis %d C", g_fan.marginC);
}

bool writeFloor(int32_t floorPct)
{
    const std::vector<rl_fan_point> pts =
        floorPct > 0 ? redline::fanCurveWithFloor(g_fan.curve, floorPct) : g_fan.curve;
    const rl_status st = rl_fan_curve_set(g_fan.gpu, pts.data(), static_cast<int32_t>(pts.size()));
    g_fan.lastWrite = GetTickCount64();
    if (st != RL_OK) {
        redline::log(RL_LOG_WARN, "fan control: stopped, the driver refused the curve (%s)", rl_status_name(st));
        g_fan.failed = true;
        return false;
    }
    g_fan.written = floorPct;
    if (floorPct > 0)
        redline::log(RL_LOG_INFO, "fan control: holding the fan at %d%%", floorPct);
    else
        redline::log(RL_LOG_INFO, "fan control: back to the plain curve");
    return true;
}

// Tuning back at factory means a driver reset, or a profile the service
// chose not to apply: the curve isn't the user's to adjust then.
bool atFactory()
{
    int32_t factory = 0;
    return rl_tuning_is_factory(g_fan.gpu, &factory) == RL_OK && factory;
}

} // namespace

namespace redline {

void fanControlForget()
{
    g_fan.hysteresis.reset();
    g_fan.written = 0;
}

} // namespace redline

RL_API rl_status rl_fan_control_tick(const wchar_t* profilePath, int32_t* active)
{
    if (!profilePath || !active)
        return RL_E_INVALID_ARG;
    *active = 0;

    const ULONGLONG now = GetTickCount64();
    std::error_code ec;
    const fs::path path(profilePath);
    const fs::file_time_type mtime = fs::last_write_time(path, ec);
    const bool haveFile = !ec;
    if (g_fan.path != profilePath || haveFile != g_fan.haveFile || (haveFile && mtime != g_fan.mtime)) {
        g_fan.path = profilePath;
        g_fan.haveFile = haveFile;
        g_fan.mtime = mtime;
        g_fan.changedAt = now;
        reload(path);
    }
    if (!g_fan.enabled || g_fan.failed)
        return RL_OK;
    *active = 1;
    if (now - g_fan.changedAt < kSettleMs)
        return RL_OK;

    rl_metrics m{};
    if (rl_metrics_get(g_fan.gpu, &m) != RL_OK)
        return RL_OK;
    // The hotspot when the GPU reports it: with a custom curve the firmware
    // follows it (amdgpu lists the curve's range as "hotspot temp" on
    // RDNA 3, and measurements on RDNA 4 show the same). The edge
    // temperature otherwise.
    double temp = 0;
    if (m.valid & RL_METRIC_HOTSPOT)
        temp = m.hotspot_c;
    else if (m.valid & RL_METRIC_TEMP)
        temp = m.temp_c;
    else
        return RL_OK;

    const int32_t floorPct = g_fan.hysteresis.update(g_fan.curve, temp, g_fan.marginC);
    // While the temperature rises the plain curve already gives at least
    // the old floor, so nothing is written until the fan has to be held.
    if (floorPct == 0 || std::abs(floorPct - g_fan.written) < kStepPct)
        return RL_OK;
    if (now - g_fan.lastWrite < kWriteEveryMs)
        return RL_OK;
    if (atFactory())
        return RL_OK;
    writeFloor(floorPct);
    return RL_OK;
}

RL_API rl_status rl_fan_control_stop(void)
{
    // Back to the user's own curve, if a floor is in the driver.
    if (g_fan.enabled && !g_fan.failed && g_fan.written > 0 && !atFactory())
        writeFloor(0);
    redline::fanControlForget();
    return RL_OK;
}
