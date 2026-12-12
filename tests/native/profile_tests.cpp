// Unit tests for the profile parser. No GPU or driver needed, so they run
// in CI. Kept dependency-free: a failed CHECK prints and fails the run.

#include <cstdio>
#include <string>

#include "fan_hysteresis.h"
#include "profile.h"

namespace {

int g_failures = 0;

#define CHECK(cond)                                                                \
    do {                                                                           \
        if (!(cond)) {                                                             \
            std::printf("%s:%d: CHECK failed: %s\n", __FILE__, __LINE__, #cond);   \
            ++g_failures;                                                          \
        }                                                                          \
    } while (0)

redline::Profile parse(const std::string& json, rl_status expected = RL_OK)
{
    redline::Profile p;
    rl_status st = redline::parseProfile(json, p);
    if (st != expected)
        std::printf("parse returned %d, expected %d for: %s\n", st, expected, json.c_str());
    CHECK(st == expected);
    return p;
}

void emptyProfile()
{
    auto p = parse(R"({"version": 1})");
    CHECK(p.gpu == 0);
    CHECK(p.applyOnStartup);
    CHECK(!p.preset);
    CHECK(!p.powerLimit);
    CHECK(!p.gfx);
    CHECK(!p.fan);
    CHECK(!p.hasCustomTuning());
}

void preset()
{
    auto p = parse(R"({"tuning": {"preset": "quiet"}})");
    CHECK(p.preset && *p.preset == RL_PRESET_QUIET);
    CHECK(p.hasCustomTuning());

    // Balanced is the stock preset, so nothing needs reapplying.
    auto b = parse(R"({"tuning": {"preset": "balanced"}})");
    CHECK(b.preset && *b.preset == RL_PRESET_BALANCED);
    CHECK(!b.hasCustomTuning());

    parse(R"({"tuning": {"preset": "ludicrous"}})", RL_E_PARSE);
}

void manual()
{
    auto p = parse(R"({
        "gpu": 1,
        "apply_on_startup": false,
        "tuning": {
            "power_limit": -10,
            "gfx": { "max_mhz": 150, "voltage_mv": -50 },
            "fan": { "zero_rpm": false, "curve": [ {"temp": 40, "speed": 30}, {"temp": 80, "speed": 90} ] }
        }
    })");
    CHECK(p.gpu == 1);
    CHECK(!p.applyOnStartup);
    CHECK(p.powerLimit && *p.powerLimit == -10);
    CHECK(p.gfx && !p.gfx->minMhz && p.gfx->maxMhz == 150 && p.gfx->voltageMv == -50);
    CHECK(p.fan && p.fan->zeroRpm == false);
    CHECK(p.fan && p.fan->curve.size() == 2);
    CHECK(p.fan && p.fan->curve[1].temp_c == 80 && p.fan->curve[1].speed_pct == 90);
    CHECK(p.hasCustomTuning());
}

void fanDefaultsAreNotCustom()
{
    // Zero RPM on with no curve is the stock fan behavior.
    auto p = parse(R"({"tuning": {"fan": {"zero_rpm": true}}})");
    CHECK(p.fan.has_value());
    CHECK(!p.hasCustomTuning());

    auto off = parse(R"({"tuning": {"fan": {"zero_rpm": false}}})");
    CHECK(off.hasCustomTuning());

    auto curve = parse(R"({"tuning": {"fan": {"curve": [{"temp": 50, "speed": 40}]}}})");
    CHECK(curve.hasCustomTuning());
}

void malformed()
{
    parse("", RL_E_PARSE);
    parse("not json", RL_E_PARSE);
    parse("[1, 2]", RL_E_PARSE);
    // A curve point missing a field is an error, not a silent zero.
    parse(R"({"tuning": {"fan": {"curve": [{"temp": 50}]}}})", RL_E_PARSE);
}

void wrongTypesAreIgnored()
{
    // Fields with the wrong type are skipped rather than failing the file.
    auto p = parse(R"({"tuning": {"power_limit": "high", "gfx": {"max_mhz": "x"}}})");
    CHECK(!p.powerLimit);
    CHECK(p.gfx && !p.gfx->maxMhz);
}

void fanHysteresisSetting()
{
    auto p = parse(R"({"tuning": {"fan": {"curve": [{"temp": 50, "speed": 40}], "hysteresis": 5}}})");
    CHECK(p.fan && p.fan->hysteresisC && *p.fan->hysteresisC == 5);
    // Out of range or the wrong type: left off.
    auto zero = parse(R"({"tuning": {"fan": {"hysteresis": 0}}})");
    CHECK(zero.fan && !zero.fan->hysteresisC);
    auto big = parse(R"({"tuning": {"fan": {"hysteresis": 40}}})");
    CHECK(big.fan && !big.fan->hysteresisC);
    auto text = parse(R"({"tuning": {"fan": {"hysteresis": "5"}}})");
    CHECK(text.fan && !text.fan->hysteresisC);
}

void fanHysteresisLogic()
{
    using redline::fanSpeedAt;
    const std::vector<rl_fan_point> c = {{40, 30}, {55, 40}, {65, 55}, {75, 75}, {85, 100}};
    CHECK(fanSpeedAt(c, 20) == 30);
    CHECK(fanSpeedAt(c, 100) == 100);
    CHECK(fanSpeedAt(c, 60) == 48);

    redline::FanHysteresis h;
    CHECK(h.update(c, 65, 5) == 0);  // first reading: the curve alone
    CHECK(h.update(c, 64, 5) == 55); // a degree cooler: held
    CHECK(h.update(c, 61, 5) == 55); // still within the margin
    CHECK(h.update(c, 59, 5) == fanSpeedAt(c, 64)); // past it: comes down
    CHECK(h.update(c, 70, 5) == 0);  // rising: the curve alone
    // Never below the curve on the way down, and nothing to hold at the
    // flat bottom of the curve.
    for (int t = 70; t >= 30; --t) {
        const int32_t f = h.update(c, t, 5);
        CHECK(f == 0 || f >= fanSpeedAt(c, t));
    }
    CHECK(h.update(c, 30, 5) == 0);

    const auto floored = redline::fanCurveWithFloor(c, 50);
    CHECK(floored[0].speed_pct == 50 && floored[2].speed_pct == 55 && floored[4].speed_pct == 100);
    CHECK(floored[1].temp_c == 55);
}

} // namespace

void vram()
{
    auto p = parse(R"({"tuning": {"vram": {"max_mhz": 2700, "timing": "fast"}}})");
    CHECK(p.vram && p.vram->maxMhz && *p.vram->maxMhz == 2700);
    CHECK(p.vram->timing && *p.vram->timing == RL_VRAM_TIMING_FAST);
    CHECK(p.hasCustomTuning());

    auto t = parse(R"({"tuning": {"vram": {"timing": "fast_2"}}})");
    CHECK(t.vram && !t.vram->maxMhz && t.vram->timing && *t.vram->timing == RL_VRAM_TIMING_FAST_2);

    parse(R"({"tuning": {"vram": {"timing": "turbo"}}})", RL_E_PARSE);
}

int main()
{
    emptyProfile();
    preset();
    vram();
    manual();
    fanDefaultsAreNotCustom();
    malformed();
    wrongTypesAreIgnored();
    fanHysteresisSetting();
    fanHysteresisLogic();
    if (g_failures)
        std::printf("%d check(s) failed\n", g_failures);
    else
        std::printf("all profile tests passed\n");
    return g_failures ? 1 : 0;
}
