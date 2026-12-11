// Global graphics features: rl_feature_* and rl_param_*.

#include "redline/redline.h"

#include "core_state.h"
#include "log.h"
#include "SDK/Include/I3DSettings3.h"

using namespace adlx;

namespace {

using redline::fromAdlx;

rl_status services(int32_t gpu, IADLXGPUPtr& g, IADLX3DSettingsServicesPtr& svc)
{
    rl_status st = redline::gpuAt(gpu, g);
    if (st != RL_OK)
        return st;
    svc = redline::state()->graphics;
    return svc == nullptr ? RL_E_NOT_SUPPORTED : RL_OK;
}

// Resolves a feature to its ADLX interface and hands it to fn. All the
// feature interfaces share IsSupported/IsEnabled/SetEnabled, so fn is
// usually a generic lambda.
template <class Fn>
rl_status visitFeature(int32_t gpu, rl_feature feature, Fn&& fn)
{
    IADLXGPUPtr g;
    IADLX3DSettingsServicesPtr svc;
    rl_status st = services(gpu, g, svc);
    if (st != RL_OK)
        return st;

    ADLX_RESULT res = ADLX_NOT_SUPPORTED;
    auto run = [&](auto& p) -> rl_status {
        if (ADLX_FAILED(res))
            return fromAdlx(res);
        if (p == nullptr)
            return RL_E_NOT_SUPPORTED;
        return fn(p);
    };

    switch (feature) {
    case RL_FEATURE_ANTI_LAG: {
        IADLX3DAntiLagPtr p;
        res = svc->GetAntiLag(g, &p);
        return run(p);
    }
    case RL_FEATURE_CHILL: {
        IADLX3DChillPtr p;
        res = svc->GetChill(g, &p);
        return run(p);
    }
    case RL_FEATURE_BOOST: {
        IADLX3DBoostPtr p;
        res = svc->GetBoost(g, &p);
        return run(p);
    }
    case RL_FEATURE_IMAGE_SHARPENING: {
        IADLX3DImageSharpeningPtr p;
        res = svc->GetImageSharpening(g, &p);
        return run(p);
    }
    case RL_FEATURE_ENHANCED_SYNC: {
        IADLX3DEnhancedSyncPtr p;
        res = svc->GetEnhancedSync(g, &p);
        return run(p);
    }
    case RL_FEATURE_FRTC: {
        IADLX3DFrameRateTargetControlPtr p;
        res = svc->GetFrameRateTargetControl(g, &p);
        return run(p);
    }
    case RL_FEATURE_RSR: {
        IADLX3DRadeonSuperResolutionPtr p;
        res = svc->GetRadeonSuperResolution(&p);
        return run(p);
    }
    case RL_FEATURE_AFMF: {
        IADLX3DSettingsServices1Ptr svc1(svc);
        if (svc1 == nullptr)
            return RL_E_NOT_SUPPORTED;
        IADLX3DAMDFluidMotionFramesPtr p;
        res = svc1->GetAMDFluidMotionFrames(&p);
        return run(p);
    }
    case RL_FEATURE_FSR_ML_UPSCALING: {
        IADLX3DSettingsServices3Ptr svc3(svc);
        if (svc3 == nullptr)
            return RL_E_NOT_SUPPORTED;
        IADLX3DFidelityFXSuperResolutionPtr p;
        res = svc3->GetFidelityFXSuperResolution(g, &p);
        return run(p);
    }
    case RL_FEATURE_FSR_ML_FRAMEGEN: {
        IADLX3DSettingsServices3Ptr svc3(svc);
        if (svc3 == nullptr)
            return RL_E_NOT_SUPPORTED;
        IADLX3DFidelityFXFrameGenUpgradePtr p;
        res = svc3->GetFidelityFXFrameGenUpgrade(g, &p);
        return run(p);
    }
    default:
        return RL_E_INVALID_ARG;
    }
}

rl_status toRlRange(ADLX_RESULT res, const ADLX_IntRange& r, rl_range* out)
{
    if (out)
        *out = rl_range{r.minValue, r.maxValue, r.step};
    return fromAdlx(res);
}

} // namespace

extern "C" {

RL_API rl_status rl_feature_get(int32_t gpu, rl_feature feature, int32_t* supported, int32_t* enabled)
{
    if (!supported || !enabled)
        return RL_E_INVALID_ARG;
    *supported = 0;
    *enabled = 0;
    return visitFeature(gpu, feature, [&](auto& p) -> rl_status {
        adlx_bool s = false;
        ADLX_RESULT res = p->IsSupported(&s);
        if (ADLX_FAILED(res))
            return fromAdlx(res);
        *supported = s ? 1 : 0;
        if (!s)
            return RL_OK;
        adlx_bool e = false;
        res = p->IsEnabled(&e);
        *enabled = e ? 1 : 0;
        return fromAdlx(res);
    });
}

RL_API rl_status rl_feature_set(int32_t gpu, rl_feature feature, int32_t enabled)
{
    rl_status st = visitFeature(gpu, feature, [&](auto& p) -> rl_status {
        adlx_bool s = false;
        ADLX_RESULT res = p->IsSupported(&s);
        if (ADLX_FAILED(res))
            return fromAdlx(res);
        if (!s)
            return RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetEnabled(enabled != 0));
    });
    return redline::logged(st, "feature %d gpu=%d enabled=%d", static_cast<int>(feature), gpu, enabled);
}

RL_API rl_status rl_param_get(int32_t gpu, rl_param param, rl_range* range, int32_t* value)
{
    if (!value)
        return RL_E_INVALID_ARG;
    *value = 0;
    IADLXGPUPtr g;
    IADLX3DSettingsServicesPtr svc;
    rl_status st = services(gpu, g, svc);
    if (st != RL_OK)
        return st;

    ADLX_IntRange r{};
    adlx_int v = 0;
    ADLX_RESULT res = ADLX_OK;
    auto done = [&]() {
        *value = v;
        return toRlRange(res, r, range);
    };

    switch (param) {
    case RL_PARAM_CHILL_MIN_FPS:
    case RL_PARAM_CHILL_MAX_FPS: {
        IADLX3DChillPtr p;
        res = svc->GetChill(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        res = p->GetFPSRange(&r);
        if (ADLX_SUCCEEDED(res))
            res = param == RL_PARAM_CHILL_MIN_FPS ? p->GetMinFPS(&v) : p->GetMaxFPS(&v);
        return done();
    }
    case RL_PARAM_BOOST_MIN_RES: {
        IADLX3DBoostPtr p;
        res = svc->GetBoost(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        res = p->GetResolutionRange(&r);
        if (ADLX_SUCCEEDED(res))
            res = p->GetResolution(&v);
        return done();
    }
    case RL_PARAM_SHARPNESS: {
        IADLX3DImageSharpeningPtr p;
        res = svc->GetImageSharpening(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        res = p->GetSharpnessRange(&r);
        if (ADLX_SUCCEEDED(res))
            res = p->GetSharpness(&v);
        return done();
    }
    case RL_PARAM_FRTC_FPS: {
        IADLX3DFrameRateTargetControlPtr p;
        res = svc->GetFrameRateTargetControl(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        res = p->GetFPSRange(&r);
        if (ADLX_SUCCEEDED(res))
            res = p->GetFPS(&v);
        return done();
    }
    case RL_PARAM_RSR_SHARPNESS: {
        IADLX3DRadeonSuperResolutionPtr p;
        res = svc->GetRadeonSuperResolution(&p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        res = p->GetSharpnessRange(&r);
        if (ADLX_SUCCEEDED(res))
            res = p->GetSharpness(&v);
        return done();
    }
    default:
        return RL_E_INVALID_ARG;
    }
}

static rl_status paramSet(int32_t gpu, rl_param param, int32_t value)
{
    IADLXGPUPtr g;
    IADLX3DSettingsServicesPtr svc;
    rl_status st = services(gpu, g, svc);
    if (st != RL_OK)
        return st;

    switch (param) {
    case RL_PARAM_CHILL_MIN_FPS:
    case RL_PARAM_CHILL_MAX_FPS: {
        IADLX3DChillPtr p;
        ADLX_RESULT res = svc->GetChill(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        return fromAdlx(param == RL_PARAM_CHILL_MIN_FPS ? p->SetMinFPS(value) : p->SetMaxFPS(value));
    }
    case RL_PARAM_BOOST_MIN_RES: {
        IADLX3DBoostPtr p;
        ADLX_RESULT res = svc->GetBoost(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetResolution(value));
    }
    case RL_PARAM_SHARPNESS: {
        IADLX3DImageSharpeningPtr p;
        ADLX_RESULT res = svc->GetImageSharpening(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetSharpness(value));
    }
    case RL_PARAM_FRTC_FPS: {
        IADLX3DFrameRateTargetControlPtr p;
        ADLX_RESULT res = svc->GetFrameRateTargetControl(g, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetFPS(value));
    }
    case RL_PARAM_RSR_SHARPNESS: {
        IADLX3DRadeonSuperResolutionPtr p;
        ADLX_RESULT res = svc->GetRadeonSuperResolution(&p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetSharpness(value));
    }
    default:
        return RL_E_INVALID_ARG;
    }
}

RL_API rl_status rl_param_set(int32_t gpu, rl_param param, int32_t value)
{
    return redline::logged(paramSet(gpu, param, value), "param %d gpu=%d value=%d", static_cast<int>(param), gpu, value);
}

} // extern "C"
