#pragma once

#include <cstdint>
#include <vector>

#include "redline/redline.h"

namespace redline {

// The fan speed a curve gives at a temperature: the first point's speed
// below it, the last point's above it and a straight line in between, as
// the GPU's firmware reads the curve.
int32_t fanSpeedAt(const std::vector<rl_fan_point>& curve, double tempC);

// The user's curve with no point below floorPct. The firmware runs this
// curve on its own, so the fan never goes below the user's curve, also if
// Redline stops.
std::vector<rl_fan_point> fanCurveWithFloor(const std::vector<rl_fan_point>& curve, int32_t floorPct);

// Hysteresis on top of a fan curve. The fan follows the curve up at once,
// but only slows down once the GPU is marginC below the temperature that
// gave the current speed, so a load that hovers around a point doesn't
// make it spin up and down.
class FanHysteresis {
public:
    void reset() { floor_ = -1; }

    // The speed to hold the fan at now, or 0 while the curve alone is
    // enough (the temperature is rising or steady at a point).
    int32_t update(const std::vector<rl_fan_point>& curve, double tempC, int32_t marginC);

private:
    int32_t floor_ = -1;
};

} // namespace redline
