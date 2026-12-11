// Display settings: rl_display_*.

#include "redline/redline.h"

#include <cstring>
#include <mutex>

#include "core_state.h"
#include "log.h"
#include "SDK/Include/IDisplaySettings.h"
#include "SDK/Include/IDisplays.h"
#include "SDK/Include/IDisplays3.h"

using namespace adlx;

namespace {

using redline::fromAdlx;

// GetDisplays can keep returning the list from startup, so a monitor
// turned on later didn't show up until restart. The list-changed event
// carries the new list: keep the latest one and use it instead.
std::mutex g_listLock;
IADLXDisplayListPtr g_list;
IADLXDisplayChangedHandlingPtr g_events;

class ListWatch final : public IADLXDisplayListChangedListener {
public:
    adlx_bool ADLX_STD_CALL OnDisplayListChanged(IADLXDisplayList* list) override
    {
        std::lock_guard lock(g_listLock);
        g_list = list;
        redline::log(RL_LOG_INFO, "display list changed: %u display(s)", list ? list->Size() : 0u);
        return true;
    }
};
ListWatch g_watch;

rl_status displayServices(IADLXDisplayServicesPtr& svc)
{
    redline::State* s = redline::state();
    if (!s)
        return RL_E_NOT_INITIALIZED;
    ADLX_RESULT res = s->session->system()->GetDisplaysServices(&svc);
    if (ADLX_FAILED(res) || svc == nullptr)
        return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
    // Once per session: start listening for monitors coming and going.
    if (g_events == nullptr && ADLX_SUCCEEDED(svc->GetDisplayChangedHandling(&g_events)) && g_events != nullptr) {
        if (ADLX_FAILED(g_events->AddDisplayListEventListener(&g_watch)))
            redline::log(RL_LOG_WARN, "display list events unavailable");
    }
    return RL_OK;
}

// The newest display list: the one from the last change event, or ADLX's.
rl_status currentList(IADLXDisplayServicesPtr& svc, IADLXDisplayListPtr& list)
{
    rl_status st = displayServices(svc);
    if (st != RL_OK)
        return st;
    {
        std::lock_guard lock(g_listLock);
        list = g_list;
    }
    if (list != nullptr)
        return RL_OK;
    ADLX_RESULT res = svc->GetDisplays(&list);
    if (ADLX_FAILED(res) || list == nullptr)
        return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
    return RL_OK;
}

// Looked up on every call, never kept, so a monitor turned on or off
// never leaves us holding a stale display.
rl_status displayAt(int32_t index, IADLXDisplayServicesPtr& svc, IADLXDisplayPtr& display)
{
    IADLXDisplayListPtr list;
    rl_status st = currentList(svc, list);
    if (st != RL_OK)
        return st;
    if (index < 0 || static_cast<adlx_uint>(index) >= list->Size())
        return RL_E_INVALID_ARG;
    ADLX_RESULT res = list->At(list->Begin() + static_cast<adlx_uint>(index), &display);
    if (ADLX_FAILED(res) || display == nullptr)
        return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
    return RL_OK;
}

// Hands the toggle's interface to fn. Every toggle interface has
// IsSupported/IsEnabled/SetEnabled.
template <class Fn>
rl_status visitToggle(int32_t index, rl_display_toggle toggle, Fn&& fn)
{
    IADLXDisplayServicesPtr svc;
    IADLXDisplayPtr d;
    rl_status st = displayAt(index, svc, d);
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

    switch (toggle) {
    case RL_DISPLAY_FREESYNC: {
        IADLXDisplayFreeSyncPtr p;
        res = svc->GetFreeSync(d, &p);
        return run(p);
    }
    case RL_DISPLAY_VSR: {
        IADLXDisplayVSRPtr p;
        res = svc->GetVirtualSuperResolution(d, &p);
        return run(p);
    }
    case RL_DISPLAY_GPU_SCALING: {
        IADLXDisplayGPUScalingPtr p;
        res = svc->GetGPUScaling(d, &p);
        return run(p);
    }
    case RL_DISPLAY_INTEGER_SCALING: {
        IADLXDisplayIntegerScalingPtr p;
        res = svc->GetIntegerScaling(d, &p);
        return run(p);
    }
    case RL_DISPLAY_HDCP: {
        IADLXDisplayHDCPPtr p;
        res = svc->GetHDCP(d, &p);
        return run(p);
    }
    case RL_DISPLAY_FREESYNC_COLOR_ACCURACY: {
        IADLXDisplayServices3Ptr svc3(svc);
        if (svc3 == nullptr)
            return RL_E_NOT_SUPPORTED;
        IADLXDisplayFreeSyncColorAccuracyPtr p;
        res = svc3->GetFreeSyncColorAccuracy(d, &p);
        return run(p);
    }
    case RL_DISPLAY_DYNAMIC_REFRESH: {
        IADLXDisplayServices3Ptr svc3(svc);
        if (svc3 == nullptr)
            return RL_E_NOT_SUPPORTED;
        IADLXDisplayDynamicRefreshRateControlPtr p;
        res = svc3->GetDynamicRefreshRateControl(d, &p);
        return run(p);
    }
    default:
        return RL_E_INVALID_ARG;
    }
}

rl_status customColor(int32_t index, IADLXDisplayCustomColorPtr& out)
{
    IADLXDisplayServicesPtr svc;
    IADLXDisplayPtr d;
    rl_status st = displayAt(index, svc, d);
    if (st != RL_OK)
        return st;
    ADLX_RESULT res = svc->GetCustomColor(d, &out);
    if (ADLX_FAILED(res) || out == nullptr)
        return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
    return RL_OK;
}

} // namespace

namespace redline {

// Called by rl_shutdown while ADLX is still up.
void displayShutdown()
{
    if (g_events != nullptr)
        g_events->RemoveDisplayListEventListener(&g_watch);
    g_events = nullptr;
    std::lock_guard lock(g_listLock);
    g_list = nullptr;
}

} // namespace redline

extern "C" {

RL_API rl_status rl_display_count(int32_t* count)
{
    if (!count)
        return RL_E_INVALID_ARG;
    *count = 0;
    IADLXDisplayServicesPtr svc;
    IADLXDisplayListPtr list;
    rl_status st = currentList(svc, list);
    if (st != RL_OK)
        return st;
    *count = static_cast<int32_t>(list->Size());
    return RL_OK;
}

RL_API rl_status rl_display_name(int32_t display, char* buf, int32_t len)
{
    if (!buf || len <= 0)
        return RL_E_INVALID_ARG;
    IADLXDisplayServicesPtr svc;
    IADLXDisplayPtr d;
    rl_status st = displayAt(display, svc, d);
    if (st != RL_OK)
        return st;
    const char* name = nullptr;
    ADLX_RESULT res = d->Name(&name);
    if (ADLX_FAILED(res))
        return fromAdlx(res);
    const size_t n = name ? std::strlen(name) : 0;
    if (n + 1 > static_cast<size_t>(len))
        return RL_E_BUFFER_TOO_SMALL;
    if (n)
        std::memcpy(buf, name, n);
    buf[n] = '\0';
    return RL_OK;
}

RL_API rl_status rl_display_info_get(int32_t display, rl_display_info* info)
{
    if (!info)
        return RL_E_INVALID_ARG;
    *info = {};
    IADLXDisplayServicesPtr svc;
    IADLXDisplayPtr d;
    rl_status st = displayAt(display, svc, d);
    if (st != RL_OK)
        return st;
    adlx_int w = 0, h = 0;
    adlx_double hz = 0;
    ADLX_DISPLAY_CONNECTOR_TYPE connector = DISPLAY_CONTYPE_UNKNOWN;
    d->NativeResolution(&w, &h);
    d->RefreshRate(&hz);
    d->ConnectorType(&connector);
    info->width = w;
    info->height = h;
    info->refresh_hz = hz;
    info->connector = static_cast<int32_t>(connector);
    return RL_OK;
}

RL_API rl_status rl_display_toggle_get(int32_t display, rl_display_toggle toggle, int32_t* supported, int32_t* enabled)
{
    if (!supported || !enabled)
        return RL_E_INVALID_ARG;
    *supported = 0;
    *enabled = 0;
    return visitToggle(display, toggle, [&](auto& p) -> rl_status {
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

RL_API rl_status rl_display_toggle_set(int32_t display, rl_display_toggle toggle, int32_t enabled)
{
    rl_status st = visitToggle(display, toggle, [&](auto& p) -> rl_status {
        adlx_bool s = false;
        ADLX_RESULT res = p->IsSupported(&s);
        if (ADLX_FAILED(res))
            return fromAdlx(res);
        if (!s)
            return RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetEnabled(enabled != 0));
    });
    return redline::logged(st, "display %d toggle %d enabled=%d", display, static_cast<int>(toggle), enabled);
}

RL_API rl_status rl_display_choice_get(int32_t display, rl_display_choice choice, int32_t* value, uint32_t* available)
{
    if (!value || !available)
        return RL_E_INVALID_ARG;
    *value = 0;
    *available = 0;
    IADLXDisplayServicesPtr svc;
    IADLXDisplayPtr d;
    rl_status st = displayAt(display, svc, d);
    if (st != RL_OK)
        return st;

    adlx_bool supported = false;
    ADLX_RESULT res = ADLX_OK;
    switch (choice) {
    case RL_DISPLAY_SCALING_MODE: {
        IADLXDisplayScalingModePtr p;
        res = svc->GetScalingMode(d, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        if (ADLX_FAILED(res = p->IsSupported(&supported)) || !supported)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        ADLX_SCALE_MODE mode = PRESERVE_ASPECT_RATIO;
        res = p->GetMode(&mode);
        *value = static_cast<int32_t>(mode);
        *available = (1u << PRESERVE_ASPECT_RATIO) | (1u << FULL_PANEL) | (1u << CENTERED);
        return fromAdlx(res);
    }
    case RL_DISPLAY_COLOR_DEPTH: {
        IADLXDisplayColorDepthPtr p;
        res = svc->GetColorDepth(d, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        if (ADLX_FAILED(res = p->IsSupported(&supported)) || !supported)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        for (int v = BPC_6; v <= BPC_16; ++v) {
            adlx_bool ok = false;
            if (ADLX_SUCCEEDED(p->IsSupportedColorDepth(static_cast<ADLX_COLOR_DEPTH>(v), &ok)) && ok)
                *available |= 1u << v;
        }
        ADLX_COLOR_DEPTH depth = BPC_UNKNOWN;
        res = p->GetValue(&depth);
        *value = static_cast<int32_t>(depth);
        return fromAdlx(res);
    }
    case RL_DISPLAY_PIXEL_FORMAT: {
        IADLXDisplayPixelFormatPtr p;
        res = svc->GetPixelFormat(d, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        if (ADLX_FAILED(res = p->IsSupported(&supported)) || !supported)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        for (int v = RGB_444_FULL; v <= YCBCR_420; ++v) {
            adlx_bool ok = false;
            if (ADLX_SUCCEEDED(p->IsSupportedPixelFormat(static_cast<ADLX_PIXEL_FORMAT>(v), &ok)) && ok)
                *available |= 1u << v;
        }
        ADLX_PIXEL_FORMAT format = FORMAT_UNKNOWN;
        res = p->GetValue(&format);
        *value = static_cast<int32_t>(format);
        return fromAdlx(res);
    }
    default:
        return RL_E_INVALID_ARG;
    }
}

static rl_status choiceSet(int32_t display, rl_display_choice choice, int32_t value)
{
    IADLXDisplayServicesPtr svc;
    IADLXDisplayPtr d;
    rl_status st = displayAt(display, svc, d);
    if (st != RL_OK)
        return st;
    ADLX_RESULT res = ADLX_OK;
    switch (choice) {
    case RL_DISPLAY_SCALING_MODE: {
        if (value < PRESERVE_ASPECT_RATIO || value > CENTERED)
            return RL_E_INVALID_ARG;
        IADLXDisplayScalingModePtr p;
        res = svc->GetScalingMode(d, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetMode(static_cast<ADLX_SCALE_MODE>(value)));
    }
    case RL_DISPLAY_COLOR_DEPTH: {
        IADLXDisplayColorDepthPtr p;
        res = svc->GetColorDepth(d, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        // Never hand the display a depth it did not list as supported.
        adlx_bool ok = false;
        if (ADLX_FAILED(p->IsSupportedColorDepth(static_cast<ADLX_COLOR_DEPTH>(value), &ok)) || !ok)
            return RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetValue(static_cast<ADLX_COLOR_DEPTH>(value)));
    }
    case RL_DISPLAY_PIXEL_FORMAT: {
        IADLXDisplayPixelFormatPtr p;
        res = svc->GetPixelFormat(d, &p);
        if (ADLX_FAILED(res) || p == nullptr)
            return ADLX_FAILED(res) ? fromAdlx(res) : RL_E_NOT_SUPPORTED;
        adlx_bool ok = false;
        if (ADLX_FAILED(p->IsSupportedPixelFormat(static_cast<ADLX_PIXEL_FORMAT>(value), &ok)) || !ok)
            return RL_E_NOT_SUPPORTED;
        return fromAdlx(p->SetValue(static_cast<ADLX_PIXEL_FORMAT>(value)));
    }
    default:
        return RL_E_INVALID_ARG;
    }
}

RL_API rl_status rl_display_choice_set(int32_t display, rl_display_choice choice, int32_t value)
{
    return redline::logged(choiceSet(display, choice, value), "display %d choice %d value=%d", display,
                           static_cast<int>(choice), value);
}

RL_API rl_status rl_display_color_get(int32_t display, rl_display_color color, rl_range* range, int32_t* value)
{
    if (!range || !value)
        return RL_E_INVALID_ARG;
    *range = {};
    *value = 0;
    IADLXDisplayCustomColorPtr p;
    rl_status st = customColor(display, p);
    if (st != RL_OK)
        return st;

    adlx_bool supported = false;
    ADLX_IntRange r{};
    adlx_int v = 0;
    ADLX_RESULT res = ADLX_OK;
    switch (color) {
    case RL_COLOR_BRIGHTNESS:
        res = p->IsBrightnessSupported(&supported);
        if (ADLX_SUCCEEDED(res) && supported && ADLX_SUCCEEDED(res = p->GetBrightnessRange(&r)))
            res = p->GetBrightness(&v);
        break;
    case RL_COLOR_CONTRAST:
        res = p->IsContrastSupported(&supported);
        if (ADLX_SUCCEEDED(res) && supported && ADLX_SUCCEEDED(res = p->GetContrastRange(&r)))
            res = p->GetContrast(&v);
        break;
    case RL_COLOR_SATURATION:
        res = p->IsSaturationSupported(&supported);
        if (ADLX_SUCCEEDED(res) && supported && ADLX_SUCCEEDED(res = p->GetSaturationRange(&r)))
            res = p->GetSaturation(&v);
        break;
    case RL_COLOR_HUE:
        res = p->IsHueSupported(&supported);
        if (ADLX_SUCCEEDED(res) && supported && ADLX_SUCCEEDED(res = p->GetHueRange(&r)))
            res = p->GetHue(&v);
        break;
    case RL_COLOR_TEMPERATURE:
        res = p->IsTemperatureSupported(&supported);
        if (ADLX_SUCCEEDED(res) && supported && ADLX_SUCCEEDED(res = p->GetTemperatureRange(&r)))
            res = p->GetTemperature(&v);
        break;
    default:
        return RL_E_INVALID_ARG;
    }
    if (ADLX_FAILED(res))
        return fromAdlx(res);
    if (!supported)
        return RL_E_NOT_SUPPORTED;
    *range = rl_range{r.minValue, r.maxValue, r.step};
    *value = v;
    return RL_OK;
}

RL_API rl_status rl_display_color_set(int32_t display, rl_display_color color, int32_t value)
{
    IADLXDisplayCustomColorPtr p;
    rl_status st = customColor(display, p);
    if (st == RL_OK) {
        ADLX_RESULT res = ADLX_OK;
        switch (color) {
        case RL_COLOR_BRIGHTNESS: res = p->SetBrightness(value); break;
        case RL_COLOR_CONTRAST: res = p->SetContrast(value); break;
        case RL_COLOR_SATURATION: res = p->SetSaturation(value); break;
        case RL_COLOR_HUE: res = p->SetHue(value); break;
        case RL_COLOR_TEMPERATURE: res = p->SetTemperature(value); break;
        default: return RL_E_INVALID_ARG;
        }
        st = fromAdlx(res);
    }
    return redline::logged(st, "display %d color %d value=%d", display, static_cast<int>(color), value);
}

} // extern "C"
