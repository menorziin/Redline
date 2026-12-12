#include "fan_hysteresis.h"

#include <algorithm>
#include <cmath>

namespace redline {

int32_t fanSpeedAt(const std::vector<rl_fan_point>& curve, double tempC)
{
    if (curve.empty())
        return 0;
    if (tempC <= curve.front().temp_c)
        return curve.front().speed_pct;
    for (size_t i = 1; i < curve.size(); ++i) {
        const rl_fan_point& a = curve[i - 1];
        const rl_fan_point& b = curve[i];
        if (tempC <= b.temp_c) {
            if (b.temp_c <= a.temp_c)
                return b.speed_pct;
            const double t = (tempC - a.temp_c) / (b.temp_c - a.temp_c);
            return static_cast<int32_t>(std::lround(a.speed_pct + t * (b.speed_pct - a.speed_pct)));
        }
    }
    return curve.back().speed_pct;
}

std::vector<rl_fan_point> fanCurveWithFloor(const std::vector<rl_fan_point>& curve, int32_t floorPct)
{
    std::vector<rl_fan_point> out = curve;
    for (rl_fan_point& p : out)
        p.speed_pct = std::max(p.speed_pct, floorPct);
    return out;
}

int32_t FanHysteresis::update(const std::vector<rl_fan_point>& curve, double tempC, int32_t marginC)
{
    const int32_t now = fanSpeedAt(curve, tempC);
    if (floor_ < 0 || now >= floor_) {
        floor_ = now;
    } else {
        // Cooler than when the fan got to floor_: let it come down only to
        // what the curve gives marginC higher, which is floor_ until the
        // GPU has cooled by the margin.
        const int32_t down = fanSpeedAt(curve, tempC + marginC);
        if (down < floor_)
            floor_ = down;
    }
    return floor_ > now ? floor_ : 0;
}

} // namespace redline
