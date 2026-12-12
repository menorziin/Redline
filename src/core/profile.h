#pragma once

#include <optional>
#include <string>
#include <vector>

#include "redline/redline.h"

namespace redline {

struct GfxSettings {
    std::optional<int32_t> minMhz;
    std::optional<int32_t> maxMhz;
    std::optional<int32_t> voltageMv;
};

struct VramSettings {
    std::optional<int32_t> maxMhz;
    std::optional<int32_t> timing; // rl_vram_timing
};

struct FanSettings {
    std::optional<bool> zeroRpm;
    std::vector<rl_fan_point> curve;
    // °C the GPU has to cool before the fan slows down (fan_hysteresis.h).
    // Run by redline-service, so it only works while it is running.
    std::optional<int32_t> hysteresisC;
};

// The hysteresis the app offers; anything else in the file is ignored.
constexpr int32_t kFanHysteresisMin = 1;
constexpr int32_t kFanHysteresisMax = 15;

// In-memory form of profile.json. Every section is optional: only what
// the user changed is written, and only what is present gets applied.
struct Profile {
    int32_t gpu = 0;
    bool applyOnStartup = true;
    std::optional<rl_preset> preset;
    std::optional<int32_t> powerLimit;
    std::optional<GfxSettings> gfx;
    std::optional<VramSettings> vram;
    std::optional<FanSettings> fan;

    bool hasCustomTuning() const
    {
        // The app only writes values that differ from stock, so anything
        // present counts, except a fan section that keeps everything at its
        // default.
        bool customFan = fan && (!fan->curve.empty() || (fan->zeroRpm && !*fan->zeroRpm));
        return (preset && *preset != RL_PRESET_BALANCED) || powerLimit || gfx || vram || customFan;
    }
};

// Parsing only; no driver access, so it is unit tested on its own.
rl_status loadProfile(const wchar_t* path, Profile& out);
rl_status parseProfile(const std::string& text, Profile& out);
// A preset and manual tuning are mutually exclusive in the driver, so a
// profile with a preset applies only the preset. Lives in api.cpp.
rl_status applyProfile(const Profile& profile);

} // namespace redline
