// Implementation of the C API in include/redline/redline.h.

#include "redline/redline.h"

#include <cstddef>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

#include "adlx_session.h"
#include "core_state.h"
#include "fan_control.h"
#include "log.h"
#include "profile.h"
#include "system_report.h"
#include "SDK/Include/IGPUManualFanTuning.h"
#include "SDK/Include/IGPUManualGFXTuning.h"
#include "SDK/Include/IGPUManualVRAMTuning.h"
#include "SDK/Include/IGPUManualPowerTuning.h"
#include "SDK/Include/IGPUPresetTuning.h"
#include "SDK/Include/IGPUTuning.h"
#include "SDK/Include/IPerformanceMonitoring2.h"
#include "SDK/Include/ISystem2.h"

using namespace adlx;

namespace {

using redline::fromAdlx;
using redline::gpuAt;
using redline::State;
using redline::logged;

State*& g_state = redline::stateRef();

rl_status copyString(const char* src, char* buf, int32_t len)
{
    if (!buf || len <= 0)
        return RL_E_INVALID_ARG;
    const size_t n = src ? std::strlen(src) : 0;
    if (n + 1 > static_cast<size_t>(len))
        return RL_E_BUFFER_TOO_SMALL;
    if (n)
        std::memcpy(buf, src, n);
    buf[n] = '\0';
    return RL_OK;
}

rl_range toRange(const ADLX_IntRange& r)
{
    return rl_range{r.minValue, r.maxValue, r.step};
}

// Fetches a tuning interface that ADLX hands out as IADLXInterface and
// casts it to the concrete type, after checking support.
template <class Ptr>
rl_status tuningInterface(int32_t gpu, Ptr& out,
                          ADLX_RESULT (ADLX_STD_CALL IADLXGPUTuningServices::*isSupported)(IADLXGPU*, adlx_bool*),
                          ADLX_RESULT (ADLX_STD_CALL IADLXGPUTuningServices::*get)(IADLXGPU*, IADLXInterface**))
{
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    if (g_state->tuning == nullptr)
        return RL_E_NOT_SUPPORTED;

    IADLXGPUTuningServices* svc = g_state->tuning;
    adlx_bool supported = false;
    ADLX_RESULT res = (svc->*isSupported)(g, &supported);
    if (ADLX_FAILED(res))
        return fromAdlx(res);
    if (!supported)
        return RL_E_NOT_SUPPORTED;

    IADLXInterfacePtr itf;
    res = (svc->*get)(g, &itf);
    if (ADLX_FAILED(res))
        return fromAdlx(res);
    out = Ptr(itf);
    return out == nullptr ? RL_E_NOT_SUPPORTED : RL_OK;
}

rl_status presetTuning(int32_t gpu, IADLXGPUPresetTuningPtr& out)
{
    return tuningInterface(gpu, out, &IADLXGPUTuningServices::IsSupportedPresetTuning,
                           &IADLXGPUTuningServices::GetPresetTuning);
}

rl_status powerTuning(int32_t gpu, IADLXManualPowerTuningPtr& out)
{
    return tuningInterface(gpu, out, &IADLXGPUTuningServices::IsSupportedManualPowerTuning,
                           &IADLXGPUTuningServices::GetManualPowerTuning);
}

rl_status gfxTuning(int32_t gpu, IADLXManualGraphicsTuning2Ptr& out)
{
    return tuningInterface(gpu, out, &IADLXGPUTuningServices::IsSupportedManualGFXTuning,
                           &IADLXGPUTuningServices::GetManualGFXTuning);
}

// Newer GPUs (RDNA 2 and later) take a single maximum memory clock;
// older ones a list of clock states, which Redline does not expose.
rl_status vramTuning(int32_t gpu, IADLXManualVRAMTuning2Ptr& out)
{
    return tuningInterface(gpu, out, &IADLXGPUTuningServices::IsSupportedManualVRAMTuning,
                           &IADLXGPUTuningServices::GetManualVRAMTuning);
}

rl_status fanTuning(int32_t gpu, IADLXManualFanTuningPtr& out)
{
    return tuningInterface(gpu, out, &IADLXGPUTuningServices::IsSupportedManualFanTuning,
                           &IADLXGPUTuningServices::GetManualFanTuning);
}

} // namespace

namespace redline {

rl_status applyProfile(const Profile& p)
{
    if (p.preset)
        return rl_preset_set(p.gpu, *p.preset);

    // Start from factory settings so sections that are no longer in the
    // profile (a custom fan curve the user turned off, for example) go
    // back to stock instead of keeping their last value.
    rl_tuning_reset(p.gpu);

    // Keep going after a failed section so one unsupported setting does
    // not block the rest, but report the first error.
    rl_status first = RL_OK;
    auto track = [&](rl_status st) {
        if (first == RL_OK && st != RL_OK)
            first = st;
    };

    if (p.gfx) {
        uint32_t mask = (p.gfx->minMhz ? RL_GFX_MIN_FREQ : 0u) | (p.gfx->maxMhz ? RL_GFX_MAX_FREQ : 0u)
            | (p.gfx->voltageMv ? RL_GFX_VOLTAGE : 0u);
        if (mask)
            track(rl_gfx_set(p.gpu, mask, p.gfx->minMhz.value_or(0), p.gfx->maxMhz.value_or(0),
                             p.gfx->voltageMv.value_or(0)));
    }
    if (p.vram) {
        uint32_t mask = (p.vram->maxMhz ? RL_VRAM_MAX_FREQ : 0u) | (p.vram->timing ? RL_VRAM_TIMING : 0u);
        if (mask)
            track(rl_vram_set(p.gpu, mask, p.vram->maxMhz.value_or(0), p.vram->timing.value_or(0)));
    }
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

extern "C" {

RL_API int32_t rl_api_version(void)
{
    return RL_API_VERSION;
}

RL_API rl_status rl_init(void)
{
    if (g_state)
        return RL_OK;

    auto state = std::make_unique<State>();
    state->session = std::make_unique<redline::AdlxSession>();
    if (!state->session->ok()) {
        redline::log(RL_LOG_ERROR, "ADLX initialization failed: %s", redline::resultName(state->session->lastResult()));
        return fromAdlx(state->session->lastResult());
    }
    redline::log(RL_LOG_INFO, "ADLX %s initialized%s", state->session->runtimeVersion().c_str(),
                 state->session->incompatibleDriver() ? " in compatibility mode" : "");

    IADLXSystem* sys = state->session->system();
    IADLXGPUListPtr list;
    ADLX_RESULT res = sys->GetGPUs(&list);
    if (ADLX_FAILED(res) || list == nullptr)
        return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;

    for (adlx_uint i = list->Begin(); i != list->End(); ++i) {
        IADLXGPUPtr gpu;
        if (ADLX_SUCCEEDED(list->At(i, &gpu)) && gpu != nullptr)
            state->gpus.push_back(gpu);
    }
    sys->GetGPUTuningServices(&state->tuning);
    sys->GetPerformanceMonitoringServices(&state->perf);
    sys->Get3DSettingsServices(&state->graphics);

    for (size_t i = 0; i < state->gpus.size(); ++i) {
        const char* name = nullptr;
        state->gpus[i]->Name(&name);
        redline::log(RL_LOG_INFO, "GPU %zu: %s", i, name ? name : "?");
    }
    g_state = state.release();
    return RL_OK;
}

RL_API void rl_shutdown(void)
{
    // Interfaces must be released before the session terminates ADLX.
    if (!g_state)
        return;
    g_state->gpus.clear();
    g_state->tuning = nullptr;
    g_state->perf = nullptr;
    g_state->graphics = nullptr;
    delete g_state;
    g_state = nullptr;
}

RL_API const char* rl_status_name(rl_status status)
{
    switch (status) {
    case RL_OK: return "RL_OK";
    case RL_E_NOT_INITIALIZED: return "RL_E_NOT_INITIALIZED";
    case RL_E_BAD_GPU: return "RL_E_BAD_GPU";
    case RL_E_NOT_SUPPORTED: return "RL_E_NOT_SUPPORTED";
    case RL_E_INVALID_ARG: return "RL_E_INVALID_ARG";
    case RL_E_BUFFER_TOO_SMALL: return "RL_E_BUFFER_TOO_SMALL";
    case RL_E_IO: return "RL_E_IO";
    case RL_E_PARSE: return "RL_E_PARSE";
    default: return redline::resultName(static_cast<ADLX_RESULT>(status));
    }
}

RL_API rl_status rl_gpu_count(int32_t* count)
{
    if (!count)
        return RL_E_INVALID_ARG;
    if (!g_state)
        return RL_E_NOT_INITIALIZED;
    *count = static_cast<int32_t>(g_state->gpus.size());
    return RL_OK;
}

RL_API rl_status rl_gpu_name(int32_t gpu, char* buf, int32_t len)
{
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    const char* name = nullptr;
    ADLX_RESULT res = g->Name(&name);
    return ADLX_SUCCEEDED(res) ? copyString(name, buf, len) : fromAdlx(res);
}

RL_API rl_status rl_gpu_driver_version(int32_t gpu, char* buf, int32_t len)
{
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    IADLXGPU2Ptr g2(g);
    if (g2 == nullptr)
        return RL_E_NOT_SUPPORTED;
    const char* ver = nullptr;
    ADLX_RESULT res = g2->DriverVersion(&ver);
    return ADLX_SUCCEEDED(res) ? copyString(ver, buf, len) : fromAdlx(res);
}

RL_API rl_status rl_gpu_software_version(int32_t gpu, char* buf, int32_t len)
{
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    IADLXGPU2Ptr g2(g);
    if (g2 == nullptr)
        return RL_E_NOT_SUPPORTED;
    const char* ver = nullptr;
    ADLX_RESULT res = g2->AMDSoftwareVersion(&ver);
    return ADLX_SUCCEEDED(res) ? copyString(ver, buf, len) : fromAdlx(res);
}

RL_API rl_status rl_gpu_vram_total(int32_t gpu, int32_t* mb)
{
    if (!mb)
        return RL_E_INVALID_ARG;
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    adlx_uint v = 0;
    ADLX_RESULT res = g->TotalVRAM(&v);
    *mb = static_cast<int32_t>(v);
    return fromAdlx(res);
}

RL_API rl_status rl_fps_get(int32_t* fps)
{
    if (!fps)
        return RL_E_INVALID_ARG;
    *fps = 0;
    if (!g_state)
        return RL_E_NOT_INITIALIZED;
    if (g_state->perf == nullptr)
        return RL_E_NOT_SUPPORTED;
    IADLXFPSPtr sample;
    ADLX_RESULT res = g_state->perf->GetCurrentFPS(&sample);
    if (ADLX_FAILED(res) || sample == nullptr)
        return RL_E_NOT_SUPPORTED; // no game running, or not measurable
    adlx_int value = 0;
    if (ADLX_FAILED(sample->FPS(&value)) || value < 0)
        return RL_E_NOT_SUPPORTED;
    *fps = value;
    return RL_OK;
}

RL_API rl_status rl_metrics_get(int32_t gpu, rl_metrics* out)
{
    if (!out)
        return RL_E_INVALID_ARG;
    *out = {};
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    if (g_state->perf == nullptr)
        return RL_E_NOT_SUPPORTED;

    IADLXGPUMetricsSupportPtr support;
    ADLX_RESULT res = g_state->perf->GetSupportedGPUMetrics(g, &support);
    if (ADLX_FAILED(res) || support == nullptr)
        return fromAdlx(res);
    IADLXGPUMetricsPtr m;
    res = g_state->perf->GetCurrentGPUMetrics(g, &m);
    if (ADLX_FAILED(res) || m == nullptr)
        return fromAdlx(res);

    adlx_bool ok = false;
    adlx_double d = 0;
    adlx_int i = 0;
    auto has = [&](ADLX_RESULT r) { return ADLX_SUCCEEDED(r) && ok; };

    if (has(support->IsSupportedGPUUsage(&ok)) && ADLX_SUCCEEDED(m->GPUUsage(&d))) {
        out->usage_pct = d;
        out->valid |= RL_METRIC_USAGE;
    }
    if (has(support->IsSupportedGPUClockSpeed(&ok)) && ADLX_SUCCEEDED(m->GPUClockSpeed(&i))) {
        out->clock_mhz = i;
        out->valid |= RL_METRIC_CLOCK;
    }
    if (has(support->IsSupportedGPUVRAMClockSpeed(&ok)) && ADLX_SUCCEEDED(m->GPUVRAMClockSpeed(&i))) {
        out->vram_clock_mhz = i;
        out->valid |= RL_METRIC_VRAM_CLOCK;
    }
    if (has(support->IsSupportedGPUTemperature(&ok)) && ADLX_SUCCEEDED(m->GPUTemperature(&d))) {
        out->temp_c = d;
        out->valid |= RL_METRIC_TEMP;
    }
    if (has(support->IsSupportedGPUHotspotTemperature(&ok)) && ADLX_SUCCEEDED(m->GPUHotspotTemperature(&d))) {
        out->hotspot_c = d;
        out->valid |= RL_METRIC_HOTSPOT;
    }
    if (has(support->IsSupportedGPUTotalBoardPower(&ok)) && ADLX_SUCCEEDED(m->GPUTotalBoardPower(&d))) {
        out->board_power_w = d;
        out->valid |= RL_METRIC_POWER;
    }
    if (has(support->IsSupportedGPUFanSpeed(&ok)) && ADLX_SUCCEEDED(m->GPUFanSpeed(&i))) {
        out->fan_rpm = i;
        out->valid |= RL_METRIC_FAN;
    }
    if (has(support->IsSupportedGPUVRAM(&ok)) && ADLX_SUCCEEDED(m->GPUVRAM(&i))) {
        out->vram_used_mb = i;
        out->valid |= RL_METRIC_VRAM;
    }
    if (has(support->IsSupportedGPUVoltage(&ok)) && ADLX_SUCCEEDED(m->GPUVoltage(&i))) {
        out->voltage_mv = i;
        out->valid |= RL_METRIC_VOLTAGE;
    }

    IADLXGPUMetricsSupport1Ptr support1(support);
    IADLXGPUMetrics1Ptr m1(m);
    if (support1 != nullptr && m1 != nullptr && has(support1->IsSupportedGPUMemoryTemperature(&ok))
        && ADLX_SUCCEEDED(m1->GPUMemoryTemperature(&d))) {
        out->mem_temp_c = d;
        out->valid |= RL_METRIC_MEM_TEMP;
    }
    return RL_OK;
}

RL_API rl_status rl_metric_range(int32_t gpu, uint32_t metric, int32_t* min, int32_t* max)
{
    if (!min || !max)
        return RL_E_INVALID_ARG;
    *min = *max = 0;
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    if (g_state->perf == nullptr)
        return RL_E_NOT_SUPPORTED;
    IADLXGPUMetricsSupportPtr support;
    ADLX_RESULT res = g_state->perf->GetSupportedGPUMetrics(g, &support);
    if (ADLX_FAILED(res) || support == nullptr)
        return fromAdlx(res);
    adlx_int lo = 0, hi = 0;
    switch (metric) {
    case RL_METRIC_USAGE: res = support->GetGPUUsageRange(&lo, &hi); break;
    case RL_METRIC_CLOCK: res = support->GetGPUClockSpeedRange(&lo, &hi); break;
    case RL_METRIC_VRAM_CLOCK: res = support->GetGPUVRAMClockSpeedRange(&lo, &hi); break;
    case RL_METRIC_TEMP: res = support->GetGPUTemperatureRange(&lo, &hi); break;
    case RL_METRIC_HOTSPOT: res = support->GetGPUHotspotTemperatureRange(&lo, &hi); break;
    case RL_METRIC_POWER: res = support->GetGPUTotalBoardPowerRange(&lo, &hi); break;
    case RL_METRIC_FAN: res = support->GetGPUFanSpeedRange(&lo, &hi); break;
    case RL_METRIC_VRAM: res = support->GetGPUVRAMRange(&lo, &hi); break;
    case RL_METRIC_VOLTAGE: res = support->GetGPUVoltageRange(&lo, &hi); break;
    default: return RL_E_INVALID_ARG;
    }
    *min = lo;
    *max = hi;
    return fromAdlx(res);
}

RL_API rl_status rl_preset_supported(int32_t gpu, rl_preset preset, int32_t* supported)
{
    if (!supported)
        return RL_E_INVALID_ARG;
    *supported = 0;
    IADLXGPUPresetTuningPtr p;
    rl_status st = presetTuning(gpu, p);
    if (st != RL_OK)
        return st;
    adlx_bool v = false;
    ADLX_RESULT res = ADLX_INVALID_ARGS;
    switch (preset) {
    case RL_PRESET_POWER_SAVER: res = p->IsSupportedPowerSaver(&v); break;
    case RL_PRESET_QUIET: res = p->IsSupportedQuiet(&v); break;
    case RL_PRESET_BALANCED: res = p->IsSupportedBalanced(&v); break;
    case RL_PRESET_TURBO: res = p->IsSupportedTurbo(&v); break;
    case RL_PRESET_RAGE: res = p->IsSupportedRage(&v); break;
    default: return RL_E_INVALID_ARG;
    }
    *supported = v ? 1 : 0;
    return fromAdlx(res);
}

RL_API rl_status rl_preset_get(int32_t gpu, rl_preset* preset)
{
    if (!preset)
        return RL_E_INVALID_ARG;
    *preset = RL_PRESET_NONE;
    IADLXGPUPresetTuningPtr p;
    rl_status st = presetTuning(gpu, p);
    if (st != RL_OK)
        return st;
    adlx_bool v = false;
    if (ADLX_SUCCEEDED(p->IsCurrentPowerSaver(&v)) && v) *preset = RL_PRESET_POWER_SAVER;
    else if (ADLX_SUCCEEDED(p->IsCurrentQuiet(&v)) && v) *preset = RL_PRESET_QUIET;
    else if (ADLX_SUCCEEDED(p->IsCurrentBalanced(&v)) && v) *preset = RL_PRESET_BALANCED;
    else if (ADLX_SUCCEEDED(p->IsCurrentTurbo(&v)) && v) *preset = RL_PRESET_TURBO;
    else if (ADLX_SUCCEEDED(p->IsCurrentRage(&v)) && v) *preset = RL_PRESET_RAGE;
    return RL_OK;
}

RL_API rl_status rl_preset_set(int32_t gpu, rl_preset preset)
{
    IADLXGPUPresetTuningPtr p;
    rl_status st = presetTuning(gpu, p);
    if (st != RL_OK)
        return st;
    switch (preset) {
    case RL_PRESET_POWER_SAVER: return logged(fromAdlx(p->SetPowerSaver()), "preset gpu=%d power_saver", gpu);
    case RL_PRESET_QUIET: return logged(fromAdlx(p->SetQuiet()), "preset gpu=%d quiet", gpu);
    case RL_PRESET_BALANCED: return logged(fromAdlx(p->SetBalanced()), "preset gpu=%d balanced", gpu);
    case RL_PRESET_TURBO: return logged(fromAdlx(p->SetTurbo()), "preset gpu=%d turbo", gpu);
    case RL_PRESET_RAGE: return logged(fromAdlx(p->SetRage()), "preset gpu=%d rage", gpu);
    default: return RL_E_INVALID_ARG;
    }
}

RL_API rl_status rl_power_limit_range(int32_t gpu, rl_range* range)
{
    if (!range)
        return RL_E_INVALID_ARG;
    IADLXManualPowerTuningPtr p;
    rl_status st = powerTuning(gpu, p);
    if (st != RL_OK)
        return st;
    ADLX_IntRange r{};
    ADLX_RESULT res = p->GetPowerLimitRange(&r);
    *range = toRange(r);
    return fromAdlx(res);
}

RL_API rl_status rl_power_limit_get(int32_t gpu, int32_t* value)
{
    if (!value)
        return RL_E_INVALID_ARG;
    IADLXManualPowerTuningPtr p;
    rl_status st = powerTuning(gpu, p);
    if (st != RL_OK)
        return st;
    adlx_int v = 0;
    ADLX_RESULT res = p->GetPowerLimit(&v);
    *value = v;
    return fromAdlx(res);
}

RL_API rl_status rl_power_limit_set(int32_t gpu, int32_t value)
{
    IADLXManualPowerTuningPtr p;
    rl_status st = powerTuning(gpu, p);
    if (st != RL_OK)
        return st;
    return logged(fromAdlx(p->SetPowerLimit(value)), "power limit gpu=%d value=%d", gpu, value);
}

RL_API rl_status rl_gfx_info_get(int32_t gpu, rl_gfx_info* info)
{
    if (!info)
        return RL_E_INVALID_ARG;
    *info = {};
    IADLXManualGraphicsTuning2Ptr p;
    rl_status st = gfxTuning(gpu, p);
    if (st != RL_OK)
        return st;

    // Read every control on its own: a GPU may expose clocks but not an
    // absolute voltage, and one failure must not hide the others.
    ADLX_IntRange r{};
    adlx_int v = 0;
    if (ADLX_SUCCEEDED(p->GetGPUMinFrequencyRange(&r)) && ADLX_SUCCEEDED(p->GetGPUMinFrequency(&v))) {
        info->min_freq = toRange(r);
        info->min_freq_value = v;
        info->valid |= RL_GFX_MIN_FREQ;
    }
    if (ADLX_SUCCEEDED(p->GetGPUMaxFrequencyRange(&r)) && ADLX_SUCCEEDED(p->GetGPUMaxFrequency(&v))) {
        info->max_freq = toRange(r);
        info->max_freq_value = v;
        info->valid |= RL_GFX_MAX_FREQ;
    }
    if (ADLX_SUCCEEDED(p->GetGPUVoltageRange(&r)) && ADLX_SUCCEEDED(p->GetGPUVoltage(&v))) {
        info->voltage = toRange(r);
        info->voltage_value = v;
        info->valid |= RL_GFX_VOLTAGE;
    }

    IADLXManualGraphicsTuning2_1Ptr p21(p);
    if (p21 != nullptr) {
        adlx_int d = 0;
        if (ADLX_SUCCEEDED(p21->GetGPUMinFrequencyDefault(&d)))
            info->min_freq_default = d;
        if (ADLX_SUCCEEDED(p21->GetGPUMaxFrequencyDefault(&d)))
            info->max_freq_default = d;
        if (ADLX_SUCCEEDED(p21->GetGPUVoltageDefault(&d)))
            info->voltage_default = d;
    }
    return info->valid ? RL_OK : RL_E_NOT_SUPPORTED;
}

RL_API rl_status rl_vram_info_get(int32_t gpu, rl_vram_info* info)
{
    if (!info)
        return RL_E_INVALID_ARG;
    *info = {};
    IADLXManualVRAMTuning2Ptr p;
    rl_status st = vramTuning(gpu, p);
    if (st != RL_OK)
        return st;

    ADLX_IntRange r{};
    adlx_int v = 0;
    if (ADLX_SUCCEEDED(p->GetMaxVRAMFrequencyRange(&r)) && ADLX_SUCCEEDED(p->GetMaxVRAMFrequency(&v))) {
        info->max_freq = toRange(r);
        info->max_freq_value = v;
        info->valid |= RL_VRAM_MAX_FREQ;
        IADLXManualVRAMTuning2_1Ptr p21(p);
        adlx_int d = 0;
        if (p21 != nullptr && ADLX_SUCCEEDED(p21->GetMaxVRAMFrequencyDefault(&d)))
            info->max_freq_default = d;
    }
    adlx_bool timingSupported = false;
    ADLX_MEMORYTIMING_DESCRIPTION timing = MEMORYTIMING_DEFAULT;
    if (ADLX_SUCCEEDED(p->IsSupportedMemoryTiming(&timingSupported)) && timingSupported &&
        ADLX_SUCCEEDED(p->GetMemoryTimingDescription(&timing))) {
        info->timing = static_cast<int32_t>(timing);
        info->valid |= RL_VRAM_TIMING;
    }
    return info->valid ? RL_OK : RL_E_NOT_SUPPORTED;
}

RL_API rl_status rl_vram_timings_get(int32_t gpu, int32_t* timings, int32_t capacity, int32_t* count)
{
    if (!count || (capacity > 0 && !timings))
        return RL_E_INVALID_ARG;
    *count = 0;
    IADLXManualVRAMTuning2Ptr p;
    rl_status st = vramTuning(gpu, p);
    if (st != RL_OK)
        return st;
    adlx_bool supported = false;
    if (ADLX_FAILED(p->IsSupportedMemoryTiming(&supported)) || !supported)
        return RL_E_NOT_SUPPORTED;
    IADLXMemoryTimingDescriptionListPtr list;
    ADLX_RESULT res = p->GetSupportedMemoryTimingDescriptionList(&list);
    if (ADLX_FAILED(res) || list == nullptr)
        return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
    const adlx_uint size = list->Size();
    for (adlx_uint i = 0; i < size; ++i) {
        IADLXMemoryTimingDescriptionPtr item;
        ADLX_MEMORYTIMING_DESCRIPTION d = MEMORYTIMING_DEFAULT;
        if (ADLX_FAILED(list->At(i, &item)) || item == nullptr || ADLX_FAILED(item->GetDescription(&d)))
            continue;
        if (*count < capacity)
            timings[*count] = static_cast<int32_t>(d);
        ++*count;
    }
    return *count > capacity ? RL_E_BUFFER_TOO_SMALL : RL_OK;
}

RL_API rl_status rl_vram_set(int32_t gpu, uint32_t mask, int32_t max_freq, int32_t timing)
{
    if ((mask & RL_VRAM_TIMING) && (timing < RL_VRAM_TIMING_DEFAULT || timing > RL_VRAM_TIMING_LEVEL_2))
        return RL_E_INVALID_ARG;
    IADLXManualVRAMTuning2Ptr p;
    rl_status st = vramTuning(gpu, p);
    if (st != RL_OK)
        return st;
    ADLX_RESULT res = ADLX_OK;
    // Timing first: a faster timing can change which clocks are stable,
    // and the driver checks the clock against the timing in effect.
    if (mask & RL_VRAM_TIMING)
        res = p->SetMemoryTimingDescription(static_cast<ADLX_MEMORYTIMING_DESCRIPTION>(timing));
    if (ADLX_SUCCEEDED(res) && (mask & RL_VRAM_MAX_FREQ))
        res = p->SetMaxVRAMFrequency(max_freq);
    return logged(fromAdlx(res), "vram gpu=%d mask=%u max=%d timing=%d", gpu, mask, max_freq, timing);
}

RL_API rl_status rl_gfx_set(int32_t gpu, uint32_t mask, int32_t min_freq, int32_t max_freq, int32_t voltage)
{
    if ((mask & RL_GFX_MIN_FREQ) && (mask & RL_GFX_MAX_FREQ) && min_freq > max_freq)
        return RL_E_INVALID_ARG;
    IADLXManualGraphicsTuning2Ptr p;
    rl_status st = gfxTuning(gpu, p);
    if (st != RL_OK)
        return st;
    ADLX_RESULT res = ADLX_OK;
    if (mask & RL_GFX_MIN_FREQ)
        res = p->SetGPUMinFrequency(min_freq);
    if (ADLX_SUCCEEDED(res) && (mask & RL_GFX_MAX_FREQ))
        res = p->SetGPUMaxFrequency(max_freq);
    if (ADLX_SUCCEEDED(res) && (mask & RL_GFX_VOLTAGE))
        res = p->SetGPUVoltage(voltage);
    return logged(fromAdlx(res), "gfx gpu=%d mask=%u min=%d max=%d voltage=%d", gpu, mask, min_freq, max_freq, voltage);
}

RL_API rl_status rl_fan_ranges(int32_t gpu, rl_range* speed_pct, rl_range* temp_c)
{
    if (!speed_pct || !temp_c)
        return RL_E_INVALID_ARG;
    IADLXManualFanTuningPtr p;
    rl_status st = fanTuning(gpu, p);
    if (st != RL_OK)
        return st;
    ADLX_IntRange s{}, t{};
    ADLX_RESULT res = p->GetFanTuningRanges(&s, &t);
    *speed_pct = toRange(s);
    *temp_c = toRange(t);
    return fromAdlx(res);
}

RL_API rl_status rl_fan_curve_get(int32_t gpu, rl_fan_point* points, int32_t capacity, int32_t* count)
{
    if (!count || (capacity > 0 && !points))
        return RL_E_INVALID_ARG;
    *count = 0;
    IADLXManualFanTuningPtr p;
    rl_status st = fanTuning(gpu, p);
    if (st != RL_OK)
        return st;
    IADLXManualFanTuningStateListPtr list;
    ADLX_RESULT res = p->GetFanTuningStates(&list);
    if (ADLX_FAILED(res) || list == nullptr)
        return fromAdlx(res);

    const int32_t n = static_cast<int32_t>(list->Size());
    *count = n;
    if (n > capacity)
        return RL_E_BUFFER_TOO_SMALL;
    for (adlx_uint i = list->Begin(); i != list->End(); ++i) {
        IADLXManualFanTuningStatePtr s;
        if (ADLX_FAILED(list->At(i, &s)) || s == nullptr)
            continue;
        adlx_int speed = 0, temp = 0;
        s->GetFanSpeed(&speed);
        s->GetTemperature(&temp);
        points[i - list->Begin()] = rl_fan_point{temp, speed};
    }
    return RL_OK;
}

RL_API rl_status rl_fan_curve_set(int32_t gpu, const rl_fan_point* points, int32_t count)
{
    if (!points || count <= 0)
        return RL_E_INVALID_ARG;
    IADLXManualFanTuningPtr p;
    rl_status st = fanTuning(gpu, p);
    if (st != RL_OK)
        return st;

    // The driver expects exactly as many points as it hands out.
    IADLXManualFanTuningStateListPtr list;
    ADLX_RESULT res = p->GetEmptyFanTuningStates(&list);
    if (ADLX_FAILED(res) || list == nullptr)
        return fromAdlx(res);
    if (static_cast<int32_t>(list->Size()) != count)
        return RL_E_INVALID_ARG;

    for (adlx_uint i = list->Begin(); i != list->End(); ++i) {
        IADLXManualFanTuningStatePtr s;
        if (ADLX_FAILED(list->At(i, &s)) || s == nullptr)
            return RL_E_INVALID_ARG;
        const rl_fan_point& pt = points[i - list->Begin()];
        s->SetTemperature(pt.temp_c);
        s->SetFanSpeed(pt.speed_pct);
    }

    // errorIndex points at the first invalid point; the call itself can
    // still succeed, so both have to be checked.
    adlx_int errorIndex = -1;
    res = p->IsValidFanTuningStates(list, &errorIndex);
    if (ADLX_FAILED(res))
        return fromAdlx(res);
    if (errorIndex >= 0)
        return logged(RL_E_INVALID_ARG, "fan curve gpu=%d (point %d invalid)", gpu, errorIndex);
    return logged(fromAdlx(p->SetFanTuningStates(list)), "fan curve gpu=%d points=%d", gpu, count);
}

RL_API rl_status rl_fan_zero_rpm_supported(int32_t gpu, int32_t* supported)
{
    if (!supported)
        return RL_E_INVALID_ARG;
    *supported = 0;
    IADLXManualFanTuningPtr p;
    rl_status st = fanTuning(gpu, p);
    if (st != RL_OK)
        return st;
    adlx_bool v = false;
    ADLX_RESULT res = p->IsSupportedZeroRPM(&v);
    *supported = v ? 1 : 0;
    return fromAdlx(res);
}

RL_API rl_status rl_fan_zero_rpm_get(int32_t gpu, int32_t* enabled)
{
    if (!enabled)
        return RL_E_INVALID_ARG;
    IADLXManualFanTuningPtr p;
    rl_status st = fanTuning(gpu, p);
    if (st != RL_OK)
        return st;
    adlx_bool v = false;
    ADLX_RESULT res = p->GetZeroRPMState(&v);
    *enabled = v ? 1 : 0;
    return fromAdlx(res);
}

RL_API rl_status rl_fan_zero_rpm_set(int32_t gpu, int32_t enabled)
{
    IADLXManualFanTuningPtr p;
    rl_status st = fanTuning(gpu, p);
    if (st != RL_OK)
        return st;
    return logged(fromAdlx(p->SetZeroRPMState(enabled != 0)), "zero rpm gpu=%d enabled=%d", gpu, enabled);
}

RL_API rl_status rl_tuning_is_factory(int32_t gpu, int32_t* factory)
{
    if (!factory)
        return RL_E_INVALID_ARG;
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    if (g_state->tuning == nullptr)
        return RL_E_NOT_SUPPORTED;
    adlx_bool v = false;
    ADLX_RESULT res = g_state->tuning->IsAtFactory(g, &v);
    *factory = v ? 1 : 0;
    return fromAdlx(res);
}

RL_API rl_status rl_tuning_reset(int32_t gpu)
{
    IADLXGPUPtr g;
    rl_status st = gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    if (g_state->tuning == nullptr)
        return RL_E_NOT_SUPPORTED;
    redline::fanControlForget();
    return logged(fromAdlx(g_state->tuning->ResetToFactory(g)), "tuning reset gpu=%d", gpu);
}

RL_API rl_status rl_profile_apply(const wchar_t* path)
{
    if (!path)
        return RL_E_INVALID_ARG;
    if (!g_state)
        return RL_E_NOT_INITIALIZED;
    redline::Profile profile;
    rl_status st = redline::loadProfile(path, profile);
    if (st != RL_OK)
        return logged(st, "load profile");
    redline::log(RL_LOG_INFO, "applying profile");
    redline::fanControlForget();
    return logged(redline::applyProfile(profile), "apply profile");
}

RL_API rl_status rl_profile_needs_reapply(const wchar_t* path, int32_t* needed)
{
    if (!path || !needed)
        return RL_E_INVALID_ARG;
    *needed = 0;
    if (!g_state)
        return RL_E_NOT_INITIALIZED;
    redline::Profile profile;
    rl_status st = redline::loadProfile(path, profile);
    if (st != RL_OK)
        return st;
    if (!profile.hasCustomTuning())
        return RL_OK;
    int32_t factory = 0;
    st = rl_tuning_is_factory(profile.gpu, &factory);
    if (st != RL_OK)
        return st;
    *needed = factory;
    return RL_OK;
}

RL_API rl_status rl_profile_validate(const wchar_t* path)
{
    if (!path)
        return RL_E_INVALID_ARG;
    redline::Profile profile;
    return redline::loadProfile(path, profile);
}

RL_API rl_status rl_profile_apply_on_startup(const wchar_t* path, int32_t* enabled)
{
    if (!path || !enabled)
        return RL_E_INVALID_ARG;
    *enabled = 0;
    redline::Profile profile;
    rl_status st = redline::loadProfile(path, profile);
    if (st != RL_OK)
        return st;
    *enabled = profile.applyOnStartup ? 1 : 0;
    return RL_OK;
}

RL_API rl_status rl_struct_layout(rl_struct_id which, int32_t* size, uint32_t* offset_hash)
{
    if (!size || !offset_hash)
        return RL_E_INVALID_ARG;
    // FNV-1a over the field offsets, in declaration order.
    uint32_t h = 2166136261u;
    auto mix = [&](size_t offset) {
        h ^= static_cast<uint32_t>(offset);
        h *= 16777619u;
    };
#define RL_FIELD(type, field) mix(offsetof(type, field))
    switch (which) {
    case RL_STRUCT_RANGE:
        RL_FIELD(rl_range, min);
        RL_FIELD(rl_range, max);
        RL_FIELD(rl_range, step);
        *size = sizeof(rl_range);
        break;
    case RL_STRUCT_METRICS:
        RL_FIELD(rl_metrics, valid);
        RL_FIELD(rl_metrics, usage_pct);
        RL_FIELD(rl_metrics, clock_mhz);
        RL_FIELD(rl_metrics, vram_clock_mhz);
        RL_FIELD(rl_metrics, temp_c);
        RL_FIELD(rl_metrics, hotspot_c);
        RL_FIELD(rl_metrics, mem_temp_c);
        RL_FIELD(rl_metrics, board_power_w);
        RL_FIELD(rl_metrics, fan_rpm);
        RL_FIELD(rl_metrics, vram_used_mb);
        RL_FIELD(rl_metrics, voltage_mv);
        *size = sizeof(rl_metrics);
        break;
    case RL_STRUCT_FAN_POINT:
        RL_FIELD(rl_fan_point, temp_c);
        RL_FIELD(rl_fan_point, speed_pct);
        *size = sizeof(rl_fan_point);
        break;
    case RL_STRUCT_GFX_INFO:
        RL_FIELD(rl_gfx_info, valid);
        RL_FIELD(rl_gfx_info, min_freq);
        RL_FIELD(rl_gfx_info, max_freq);
        RL_FIELD(rl_gfx_info, voltage);
        RL_FIELD(rl_gfx_info, min_freq_value);
        RL_FIELD(rl_gfx_info, max_freq_value);
        RL_FIELD(rl_gfx_info, voltage_value);
        RL_FIELD(rl_gfx_info, min_freq_default);
        RL_FIELD(rl_gfx_info, max_freq_default);
        RL_FIELD(rl_gfx_info, voltage_default);
        *size = sizeof(rl_gfx_info);
        break;
    case RL_STRUCT_VRAM_INFO:
        RL_FIELD(rl_vram_info, valid);
        RL_FIELD(rl_vram_info, max_freq);
        RL_FIELD(rl_vram_info, max_freq_value);
        RL_FIELD(rl_vram_info, max_freq_default);
        RL_FIELD(rl_vram_info, timing);
        *size = sizeof(rl_vram_info);
        break;
    case RL_STRUCT_DISPLAY_INFO:
        RL_FIELD(rl_display_info, width);
        RL_FIELD(rl_display_info, height);
        RL_FIELD(rl_display_info, refresh_hz);
        RL_FIELD(rl_display_info, connector);
        *size = sizeof(rl_display_info);
        break;
    default:
        return RL_E_INVALID_ARG;
    }
#undef RL_FIELD
    *offset_hash = h;
    return RL_OK;
}

RL_API rl_status rl_report(char* buf, int32_t len, int32_t* needed)
{
    if (!g_state)
        return RL_E_NOT_INITIALIZED;
    const std::string text = redline::formatReport(redline::buildSystemReport(*g_state->session));
    if (needed)
        *needed = static_cast<int32_t>(text.size() + 1);
    if (!buf)
        return len == 0 ? RL_OK : RL_E_INVALID_ARG;
    return copyString(text.c_str(), buf, len);
}

} // extern "C"
