#include "profile.h"

#include <filesystem>
#include <fstream>
#include <string>

#include <nlohmann/json.hpp>

namespace redline {
namespace {

using nlohmann::json;

std::optional<rl_preset> presetFromName(const std::string& name)
{
    if (name == "power_saver") return RL_PRESET_POWER_SAVER;
    if (name == "quiet") return RL_PRESET_QUIET;
    if (name == "balanced") return RL_PRESET_BALANCED;
    if (name == "turbo") return RL_PRESET_TURBO;
    if (name == "rage") return RL_PRESET_RAGE;
    return std::nullopt;
}

} // namespace

rl_status loadProfile(const wchar_t* path, Profile& out)
{
    std::ifstream in{std::filesystem::path(path), std::ios::binary};
    if (!in)
        return RL_E_IO;

    json j = json::parse(in, nullptr, /*allow_exceptions=*/false);
    if (j.is_discarded() || !j.is_object())
        return RL_E_PARSE;

    try {
        out = Profile{};
        out.gpu = j.value("gpu", 0);
        out.applyOnStartup = j.value("apply_on_startup", true);

        const json& t = j.contains("tuning") ? j["tuning"] : json::object();
        if (t.contains("preset") && t["preset"].is_string()) {
            out.preset = presetFromName(t["preset"].get<std::string>());
            if (!out.preset)
                return RL_E_PARSE;
        }
        if (t.contains("power_limit") && t["power_limit"].is_number_integer())
            out.powerLimit = t["power_limit"].get<int32_t>();
        if (t.contains("gfx") && t["gfx"].is_object()) {
            const json& g = t["gfx"];
            out.gfx = GfxSettings{g.at("min_mhz").get<int32_t>(), g.at("max_mhz").get<int32_t>(),
                                  g.at("voltage_mv").get<int32_t>()};
        }
        if (t.contains("fan") && t["fan"].is_object()) {
            const json& f = t["fan"];
            FanSettings fan;
            if (f.contains("zero_rpm") && f["zero_rpm"].is_boolean())
                fan.zeroRpm = f["zero_rpm"].get<bool>();
            if (f.contains("curve") && f["curve"].is_array()) {
                for (const json& p : f["curve"])
                    fan.curve.push_back(rl_fan_point{p.at("temp").get<int32_t>(), p.at("speed").get<int32_t>()});
            }
            out.fan = fan;
        }
    } catch (const json::exception&) {
        return RL_E_PARSE;
    }
    return RL_OK;
}

rl_status applyProfile(const Profile& p)
{
    if (p.preset)
        return rl_preset_set(p.gpu, *p.preset);

    // Keep going after a failed section so one unsupported setting does
    // not block the rest, but report the first error.
    rl_status first = RL_OK;
    auto track = [&](rl_status st) {
        if (first == RL_OK && st != RL_OK)
            first = st;
    };

    if (p.gfx)
        track(rl_gfx_set(p.gpu, p.gfx->minMhz, p.gfx->maxMhz, p.gfx->voltageMv));
    if (p.powerLimit)
        track(rl_power_limit_set(p.gpu, *p.powerLimit));
    if (p.fan) {
        if (!p.fan->curve.empty())
            track(rl_fan_curve_set(p.gpu, p.fan->curve.data(), static_cast<int32_t>(p.fan->curve.size())));
        if (p.fan->zeroRpm)
            track(rl_fan_zero_rpm_set(p.gpu, *p.fan->zeroRpm ? 1 : 0));
    }
    return first;
}

} // namespace redline
