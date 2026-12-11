// Driver stress test: rl_stress_*.

#include "redline/redline.h"

#include <atomic>

#include "core_state.h"
#include "log.h"
#include "SDK/Include/ISystem3.h"

using namespace adlx;

namespace {

std::atomic<int32_t> g_stress{RL_STRESS_IDLE};

// ADLX calls this from its own thread when the test ends. The listener
// lives for the whole process, so it outlives any running test.
class StressListener final : public IADLXGPUStressTestFinishedListener {
public:
    adlx_bool ADLX_STD_CALL OnGPUStressTestFinished(IADLXGPU3*, adlx_bool result) override
    {
        g_stress = result ? RL_STRESS_PASSED : RL_STRESS_FAILED;
        redline::log(result ? RL_LOG_INFO : RL_LOG_WARN, "stress test finished: %s", result ? "passed" : "failed");
        return true;
    }
};

StressListener g_listener;

rl_status gpu3(int32_t gpu, IADLXGPU3Ptr& out)
{
    IADLXGPUPtr g;
    rl_status st = redline::gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    out = IADLXGPU3Ptr(g);
    return out == nullptr ? RL_E_NOT_SUPPORTED : RL_OK;
}

} // namespace

extern "C" {

RL_API rl_status rl_stress_supported(int32_t gpu, int32_t* supported)
{
    if (!supported)
        return RL_E_INVALID_ARG;
    *supported = 0;
    IADLXGPU3Ptr g;
    rl_status st = gpu3(gpu, g);
    if (st != RL_OK)
        return st;
    adlx_bool s = false;
    ADLX_RESULT res = g->IsSupportedStressTest(&s);
    *supported = s ? 1 : 0;
    return redline::fromAdlx(res);
}

RL_API rl_status rl_stress_start(int32_t gpu, int32_t seconds)
{
    if (seconds <= 0)
        return RL_E_INVALID_ARG;
    if (g_stress == RL_STRESS_RUNNING)
        return static_cast<rl_status>(ADLX_PENDING_OPERATION);
    IADLXGPU3Ptr g;
    rl_status st = gpu3(gpu, g);
    if (st != RL_OK)
        return st;
    g_stress = RL_STRESS_RUNNING;
    ADLX_RESULT res = g->StartStressTest(&g_listener, static_cast<adlx_uint>(seconds));
    if (ADLX_FAILED(res))
        g_stress = RL_STRESS_IDLE;
    return redline::logged(redline::fromAdlx(res), "stress test start gpu=%d seconds=%d", gpu, seconds);
}

RL_API rl_status rl_stress_state_get(rl_stress_state* state)
{
    if (!state)
        return RL_E_INVALID_ARG;
    *state = static_cast<rl_stress_state>(g_stress.load());
    return RL_OK;
}

} // extern "C"
