#pragma once

#include <memory>
#include <vector>

#include "redline/redline.h"
#include "adlx_session.h"
#include "SDK/Include/I3DSettings.h"
#include "SDK/Include/IGPUTuning.h"
#include "SDK/Include/IPerformanceMonitoring.h"

namespace redline {

// Process-wide state behind the C API, created by rl_init.
struct State {
    std::unique_ptr<AdlxSession> session;
    std::vector<adlx::IADLXGPUPtr> gpus;
    adlx::IADLXGPUTuningServicesPtr tuning;
    adlx::IADLXPerformanceMonitoringServicesPtr perf;
    adlx::IADLX3DSettingsServicesPtr graphics;
};

// Stops the display list events (display.cpp); before ADLX goes away.
void displayShutdown();

inline State*& stateRef()
{
    static State* s = nullptr;
    return s;
}

inline State* state()
{
    return stateRef();
}

inline rl_status fromAdlx(ADLX_RESULT res)
{
    if (ADLX_SUCCEEDED(res))
        return RL_OK;
    if (res == ADLX_NOT_SUPPORTED)
        return RL_E_NOT_SUPPORTED;
    return static_cast<rl_status>(res);
}

inline rl_status gpuAt(int32_t index, adlx::IADLXGPUPtr& out)
{
    State* s = state();
    if (!s)
        return RL_E_NOT_INITIALIZED;
    if (index < 0 || index >= static_cast<int32_t>(s->gpus.size()))
        return RL_E_BAD_GPU;
    out = s->gpus[index];
    return RL_OK;
}

} // namespace redline
