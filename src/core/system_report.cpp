#include "system_report.h"

#include <cstdio>
#include <sstream>

#include "adlx_session.h"
#include "SDK/Include/I3DSettings3.h"
#include "SDK/Include/IDisplaySettings.h"
#include "SDK/Include/IDisplays.h"
#include "SDK/Include/IGPUManualFanTuning.h"
#include "SDK/Include/IGPUManualGFXTuning.h"
#include "SDK/Include/IGPUManualVRAMTuning.h"
#include "SDK/Include/IGPUManualPowerTuning.h"
#include "SDK/Include/IGPUTuning.h"
#include "SDK/Include/IPerformanceMonitoring.h"
#include "SDK/Include/ISystem2.h"

using namespace adlx;

namespace redline {
namespace {

std::string str(const char* s)
{
    return (s && *s) ? s : "(empty)";
}

std::string fail(ADLX_RESULT res)
{
    return std::string("error: ") + resultName(res);
}

std::string yesNo(bool v)
{
    return v ? "yes" : "no";
}

std::string fmt(double v, const char* unit)
{
    char buf[64];
    std::snprintf(buf, sizeof(buf), "%.1f %s", v, unit);
    return buf;
}

// Most ADLX feature interfaces share IsSupported/IsEnabled, so one helper
// covers the whole set of toggles we care about.
template <class Ptr>
std::string toggleState(ADLX_RESULT getRes, const Ptr& feature)
{
    if (ADLX_FAILED(getRes) || feature == nullptr)
        return fail(getRes == ADLX_OK ? ADLX_NOT_SUPPORTED : getRes);

    adlx_bool supported = false;
    ADLX_RESULT res = feature->IsSupported(&supported);
    if (ADLX_FAILED(res))
        return fail(res);
    if (!supported)
        return "not supported";

    adlx_bool enabled = false;
    res = feature->IsEnabled(&enabled);
    if (ADLX_FAILED(res))
        return "supported (state: " + fail(res) + ")";
    return enabled ? "supported, enabled" : "supported, disabled";
}

void addGpuInfo(ReportSection& s, IADLXGPUPtr gpu)
{
    const char* text = nullptr;
    s.add("Name", ADLX_SUCCEEDED(gpu->Name(&text)) ? str(text) : "?");

    adlx_uint vram = 0;
    if (ADLX_SUCCEEDED(gpu->TotalVRAM(&vram)))
        s.add("VRAM", std::to_string(vram) + " MB");
    if (ADLX_SUCCEEDED(gpu->VRAMType(&text)))
        s.add("VRAM type", str(text));
    if (ADLX_SUCCEEDED(gpu->DeviceId(&text)))
        s.add("Device ID", str(text));

    const char *part = nullptr, *ver = nullptr, *date = nullptr;
    if (ADLX_SUCCEEDED(gpu->BIOSInfo(&part, &ver, &date)))
        s.add("VBIOS", str(part) + " / " + str(ver) + " / " + str(date));

    IADLXGPU2Ptr gpu2(gpu);
    if (gpu2 == nullptr) {
        s.add("Driver versions", "IADLXGPU2 not available (old driver)");
        return;
    }
    ADLX_RESULT res = gpu2->DriverVersion(&text);
    s.add("Driver version", ADLX_SUCCEEDED(res) ? str(text) : fail(res));
    res = gpu2->AMDWindowsDriverVersion(&text);
    s.add("Windows driver version", ADLX_SUCCEEDED(res) ? str(text) : fail(res));
    // Expected to be empty or fail when AMD Software is not installed.
    res = gpu2->AMDSoftwareVersion(&text);
    s.add("AMD Software version", ADLX_SUCCEEDED(res) ? str(text) : fail(res));
}

void addTuning(ReportSection& s, IADLXSystem* sys, IADLXGPUPtr gpu)
{
    IADLXGPUTuningServicesPtr tuning;
    ADLX_RESULT res = sys->GetGPUTuningServices(&tuning);
    if (ADLX_FAILED(res) || tuning == nullptr) {
        s.add("Tuning services", fail(res));
        return;
    }

    IADLXGPUTuningServices* t = tuning;
    auto check = [&](const char* name, auto fn) {
        adlx_bool supported = false;
        ADLX_RESULT r = (t->*fn)(gpu, &supported);
        s.add(name, ADLX_SUCCEEDED(r) ? yesNo(supported) : fail(r));
    };
    check("Auto tuning (auto OC/UV)", &IADLXGPUTuningServices::IsSupportedAutoTuning);
    check("Preset tuning", &IADLXGPUTuningServices::IsSupportedPresetTuning);
    check("Manual GFX (clock/voltage)", &IADLXGPUTuningServices::IsSupportedManualGFXTuning);
    check("Manual VRAM", &IADLXGPUTuningServices::IsSupportedManualVRAMTuning);
    check("Manual fan curve", &IADLXGPUTuningServices::IsSupportedManualFanTuning);
    check("Manual power limit", &IADLXGPUTuningServices::IsSupportedManualPowerTuning);

    auto rangeText = [](ADLX_RESULT r, const ADLX_IntRange& range, ADLX_RESULT vr, adlx_int value) {
        if (ADLX_FAILED(r))
            return fail(r);
        std::string text = std::to_string(range.minValue) + " .. " + std::to_string(range.maxValue) + " step "
            + std::to_string(range.step);
        text += ADLX_SUCCEEDED(vr) ? ", current " + std::to_string(value) : ", current " + fail(vr);
        return text;
    };

    // Clock/voltage details: which interface the driver hands out and
    // which controls actually answer.
    IADLXInterfacePtr gfxItf;
    res = t->GetManualGFXTuning(gpu, &gfxItf);
    if (ADLX_FAILED(res) || gfxItf == nullptr) {
        s.add("GFX interface", fail(res));
    } else {
        IADLXManualGraphicsTuning2Ptr g2(gfxItf);
        IADLXManualGraphicsTuning1Ptr g1(gfxItf);
        if (g2 != nullptr) {
            IADLXManualGraphicsTuning2_1Ptr g21(gfxItf);
            s.add("GFX interface", g21 != nullptr ? "IADLXManualGraphicsTuning2_1" : "IADLXManualGraphicsTuning2");
            ADLX_IntRange r{};
            adlx_int v = 0;
            ADLX_RESULT rr = g2->GetGPUMinFrequencyRange(&r);
            ADLX_RESULT vr = g2->GetGPUMinFrequency(&v);
            s.add("GFX min frequency (MHz)", rangeText(rr, r, vr, v));
            rr = g2->GetGPUMaxFrequencyRange(&r);
            vr = g2->GetGPUMaxFrequency(&v);
            s.add("GFX max frequency (MHz)", rangeText(rr, r, vr, v));
            rr = g2->GetGPUVoltageRange(&r);
            vr = g2->GetGPUVoltage(&v);
            s.add("GFX voltage (mV)", rangeText(rr, r, vr, v));
        } else if (g1 != nullptr) {
            s.add("GFX interface", "IADLXManualGraphicsTuning1 (per-state tuning)");
        } else {
            s.add("GFX interface", "unknown");
        }
    }

    // Memory: newer GPUs take one maximum clock plus a timing preset.
    IADLXInterfacePtr vramItf;
    res = t->GetManualVRAMTuning(gpu, &vramItf);
    if (ADLX_FAILED(res) || vramItf == nullptr) {
        s.add("VRAM interface", fail(res));
    } else {
        IADLXManualVRAMTuning2Ptr v2(vramItf);
        if (v2 != nullptr) {
            IADLXManualVRAMTuning2_1Ptr v21(vramItf);
            s.add("VRAM interface", v21 != nullptr ? "IADLXManualVRAMTuning2_1" : "IADLXManualVRAMTuning2");
            ADLX_IntRange r{};
            adlx_int v = 0;
            ADLX_RESULT rr = v2->GetMaxVRAMFrequencyRange(&r);
            ADLX_RESULT vr = v2->GetMaxVRAMFrequency(&v);
            std::string text = rangeText(rr, r, vr, v);
            adlx_int d = 0;
            if (v21 != nullptr && ADLX_SUCCEEDED(v21->GetMaxVRAMFrequencyDefault(&d)))
                text += ", default " + std::to_string(d);
            s.add("VRAM max frequency (MHz)", text);
            adlx_bool timing = false;
            ADLX_MEMORYTIMING_DESCRIPTION current = MEMORYTIMING_DEFAULT;
            ADLX_RESULT tr = v2->IsSupportedMemoryTiming(&timing);
            if (ADLX_FAILED(tr)) {
                s.add("VRAM memory timing", fail(tr));
            } else if (!timing) {
                s.add("VRAM memory timing", "not supported");
            } else {
                std::string list;
                IADLXMemoryTimingDescriptionListPtr descs;
                if (ADLX_SUCCEEDED(v2->GetSupportedMemoryTimingDescriptionList(&descs)) && descs != nullptr) {
                    for (adlx_uint i = 0; i < descs->Size(); ++i) {
                        IADLXMemoryTimingDescriptionPtr item;
                        ADLX_MEMORYTIMING_DESCRIPTION dd = MEMORYTIMING_DEFAULT;
                        if (ADLX_SUCCEEDED(descs->At(i, &item)) && item != nullptr &&
                            ADLX_SUCCEEDED(item->GetDescription(&dd)))
                            list += (list.empty() ? "" : ", ") + std::to_string(static_cast<int>(dd));
                    }
                }
                ADLX_RESULT cr = v2->GetMemoryTimingDescription(&current);
                s.add("VRAM memory timing", "presets [" + list + "], current " +
                                               (ADLX_SUCCEEDED(cr) ? std::to_string(static_cast<int>(current)) : fail(cr)));
            }
        } else {
            s.add("VRAM interface", "IADLXManualVRAMTuning1 (per-state tuning)");
        }
    }

    IADLXInterfacePtr powerItf;
    res = t->GetManualPowerTuning(gpu, &powerItf);
    IADLXManualPowerTuningPtr power(powerItf);
    if (ADLX_SUCCEEDED(res) && power != nullptr) {
        ADLX_IntRange r{};
        adlx_int v = 0;
        ADLX_RESULT rr = power->GetPowerLimitRange(&r);
        ADLX_RESULT vr = power->GetPowerLimit(&v);
        s.add("Power limit (%)", rangeText(rr, r, vr, v));
    }

    IADLXInterfacePtr fanItf;
    res = t->GetManualFanTuning(gpu, &fanItf);
    IADLXManualFanTuningPtr fan(fanItf);
    if (ADLX_SUCCEEDED(res) && fan != nullptr) {
        ADLX_IntRange speed{}, temp{};
        if (ADLX_SUCCEEDED(fan->GetFanTuningRanges(&speed, &temp))) {
            s.add("Fan speed range (%)", std::to_string(speed.minValue) + " .. " + std::to_string(speed.maxValue));
            s.add("Fan temperature range (C)", std::to_string(temp.minValue) + " .. " + std::to_string(temp.maxValue));
        }
        IADLXManualFanTuningStateListPtr states;
        if (ADLX_SUCCEEDED(fan->GetFanTuningStates(&states)) && states != nullptr)
            s.add("Fan curve points", std::to_string(states->Size()));
    }
}

void addMetrics(ReportSection& s, IADLXSystem* sys, IADLXGPUPtr gpu)
{
    IADLXPerformanceMonitoringServicesPtr perf;
    ADLX_RESULT res = sys->GetPerformanceMonitoringServices(&perf);
    if (ADLX_FAILED(res) || perf == nullptr) {
        s.add("Monitoring services", fail(res));
        return;
    }

    IADLXGPUMetricsSupportPtr support;
    IADLXGPUMetricsPtr m;
    if (ADLX_FAILED(perf->GetSupportedGPUMetrics(gpu, &support)) || support == nullptr) {
        s.add("Metrics", "support query failed");
        return;
    }
    res = perf->GetCurrentGPUMetrics(gpu, &m);
    if (ADLX_FAILED(res) || m == nullptr) {
        s.add("Metrics", fail(res));
        return;
    }

    adlx_bool ok = false;
    adlx_double d = 0;
    adlx_int i = 0;
    if (ADLX_SUCCEEDED(support->IsSupportedGPUUsage(&ok)) && ok && ADLX_SUCCEEDED(m->GPUUsage(&d)))
        s.add("Usage", fmt(d, "%"));
    if (ADLX_SUCCEEDED(support->IsSupportedGPUClockSpeed(&ok)) && ok && ADLX_SUCCEEDED(m->GPUClockSpeed(&i)))
        s.add("Clock", std::to_string(i) + " MHz");
    if (ADLX_SUCCEEDED(support->IsSupportedGPUTemperature(&ok)) && ok && ADLX_SUCCEEDED(m->GPUTemperature(&d)))
        s.add("Temperature", fmt(d, "C"));
    if (ADLX_SUCCEEDED(support->IsSupportedGPUHotspotTemperature(&ok)) && ok && ADLX_SUCCEEDED(m->GPUHotspotTemperature(&d)))
        s.add("Hotspot", fmt(d, "C"));
    if (ADLX_SUCCEEDED(support->IsSupportedGPUTotalBoardPower(&ok)) && ok && ADLX_SUCCEEDED(m->GPUTotalBoardPower(&d)))
        s.add("Board power", fmt(d, "W"));
    if (ADLX_SUCCEEDED(support->IsSupportedGPUFanSpeed(&ok)) && ok && ADLX_SUCCEEDED(m->GPUFanSpeed(&i)))
        s.add("Fan", std::to_string(i) + " RPM");
    if (ADLX_SUCCEEDED(support->IsSupportedGPUVRAM(&ok)) && ok && ADLX_SUCCEEDED(m->GPUVRAM(&i)))
        s.add("VRAM used", std::to_string(i) + " MB");
}

void add3DSettings(ReportSection& s, IADLXSystem* sys, IADLXGPUPtr gpu)
{
    IADLX3DSettingsServicesPtr svc;
    ADLX_RESULT res = sys->Get3DSettingsServices(&svc);
    if (ADLX_FAILED(res) || svc == nullptr) {
        s.add("3D settings services", fail(res));
        return;
    }

    {
        IADLX3DAntiLagPtr p;
        res = svc->GetAntiLag(gpu, &p);
        s.add("Anti-Lag", toggleState(res, p));
    }
    {
        IADLX3DChillPtr p;
        res = svc->GetChill(gpu, &p);
        s.add("Chill", toggleState(res, p));
    }
    {
        IADLX3DBoostPtr p;
        res = svc->GetBoost(gpu, &p);
        s.add("Boost", toggleState(res, p));
    }
    {
        IADLX3DImageSharpeningPtr p;
        res = svc->GetImageSharpening(gpu, &p);
        s.add("Image Sharpening", toggleState(res, p));
    }
    {
        IADLX3DEnhancedSyncPtr p;
        res = svc->GetEnhancedSync(gpu, &p);
        s.add("Enhanced Sync", toggleState(res, p));
    }
    {
        IADLX3DFrameRateTargetControlPtr p;
        res = svc->GetFrameRateTargetControl(gpu, &p);
        s.add("Frame Rate Target Control", toggleState(res, p));
    }
    {
        IADLX3DRadeonSuperResolutionPtr p;
        res = svc->GetRadeonSuperResolution(&p);
        s.add("Radeon Super Resolution", toggleState(res, p));
    }

    IADLX3DSettingsServices1Ptr svc1(svc);
    if (svc1 == nullptr) {
        s.add("Fluid Motion Frames", "IADLX3DSettingsServices1 not available");
    } else {
        IADLX3DAMDFluidMotionFramesPtr p;
        res = svc1->GetAMDFluidMotionFrames(&p);
        s.add("Fluid Motion Frames", toggleState(res, p));
    }

    IADLX3DSettingsServices3Ptr svc3(svc);
    if (svc3 == nullptr) {
        s.add("FSR upgrade (ML upscaling)", "IADLX3DSettingsServices3 not available (driver too old?)");
        s.add("FSR Frame Gen upgrade (ML)", "IADLX3DSettingsServices3 not available (driver too old?)");
        return;
    }
    {
        IADLX3DFidelityFXSuperResolutionPtr p;
        res = svc3->GetFidelityFXSuperResolution(gpu, &p);
        s.add("FSR upgrade (ML upscaling)", toggleState(res, p));
    }
    {
        IADLX3DFidelityFXFrameGenUpgradePtr p;
        res = svc3->GetFidelityFXFrameGenUpgrade(gpu, &p);
        std::string state = toggleState(res, p);
        if (p != nullptr) {
            ADLX_FFX_FRAME_GEN_RATIO ratio = FFX_FRAME_GEN_UNKNOWN;
            if (ADLX_SUCCEEDED(p->GetRatio(&ratio)))
                state += ratio == FFX_FRAME_GEN_2X ? ", ratio 2x" : ", ratio unknown";
        }
        s.add("FSR Frame Gen upgrade (ML)", state);
    }
}

void addDisplays(SystemReport& report, IADLXSystem* sys)
{
    IADLXDisplayServicesPtr svc;
    ADLX_RESULT res = sys->GetDisplaysServices(&svc);
    if (ADLX_FAILED(res) || svc == nullptr) {
        ReportSection s{"Displays"};
        s.add("Display services", fail(res));
        report.sections.push_back(std::move(s));
        return;
    }

    IADLXDisplayListPtr list;
    res = svc->GetDisplays(&list);
    if (ADLX_FAILED(res) || list == nullptr) {
        ReportSection s{"Displays"};
        s.add("Display list", fail(res));
        report.sections.push_back(std::move(s));
        return;
    }

    for (adlx_uint i = list->Begin(); i != list->End(); ++i) {
        IADLXDisplayPtr display;
        if (ADLX_FAILED(list->At(i, &display)) || display == nullptr)
            continue;

        ReportSection s{"Display " + std::to_string(i)};
        const char* name = nullptr;
        s.add("Name", ADLX_SUCCEEDED(display->Name(&name)) ? str(name) : "?");

        adlx_int w = 0, h = 0;
        if (ADLX_SUCCEEDED(display->NativeResolution(&w, &h)))
            s.add("Native resolution", std::to_string(w) + "x" + std::to_string(h));
        adlx_double hz = 0;
        if (ADLX_SUCCEEDED(display->RefreshRate(&hz)))
            s.add("Refresh rate", fmt(hz, "Hz"));

        {
            IADLXDisplayFreeSyncPtr p;
            res = svc->GetFreeSync(display, &p);
            s.add("FreeSync", toggleState(res, p));
        }
        {
            IADLXDisplayVSRPtr p;
            res = svc->GetVirtualSuperResolution(display, &p);
            s.add("Virtual Super Resolution", toggleState(res, p));
        }
        {
            IADLXDisplayGPUScalingPtr p;
            res = svc->GetGPUScaling(display, &p);
            s.add("GPU scaling", toggleState(res, p));
        }
        {
            IADLXDisplayIntegerScalingPtr p;
            res = svc->GetIntegerScaling(display, &p);
            s.add("Integer scaling", toggleState(res, p));
        }
        report.sections.push_back(std::move(s));
    }
}

} // namespace

SystemReport buildSystemReport(AdlxSession& session)
{
    SystemReport report;

    ReportSection adlx{"ADLX"};
    adlx.add("Initialize", resultName(session.lastResult()));
    if (!session.ok()) {
        adlx.add("Hint", "amdadlx64.dll not found or failed to load. Is the AMD display driver installed?");
        report.sections.push_back(std::move(adlx));
        return report;
    }
    adlx.add("Runtime version", str(session.runtimeVersion().c_str()));
    adlx.add("Compatibility mode", yesNo(session.incompatibleDriver()));
    report.sections.push_back(std::move(adlx));

    IADLXSystem* sys = session.system();
    IADLXGPUListPtr gpus;
    ADLX_RESULT res = sys->GetGPUs(&gpus);
    if (ADLX_FAILED(res) || gpus == nullptr) {
        ReportSection s{"GPUs"};
        s.add("GPU list", fail(res));
        report.sections.push_back(std::move(s));
        return report;
    }

    for (adlx_uint i = gpus->Begin(); i != gpus->End(); ++i) {
        IADLXGPUPtr gpu;
        if (ADLX_FAILED(gpus->At(i, &gpu)) || gpu == nullptr)
            continue;
        const std::string idx = std::to_string(i);

        ReportSection info{"GPU " + idx};
        addGpuInfo(info, gpu);
        report.sections.push_back(std::move(info));

        ReportSection tuning{"GPU " + idx + " / Tuning support"};
        addTuning(tuning, sys, gpu);
        report.sections.push_back(std::move(tuning));

        ReportSection metrics{"GPU " + idx + " / Current metrics"};
        addMetrics(metrics, sys, gpu);
        report.sections.push_back(std::move(metrics));

        ReportSection graphics{"GPU " + idx + " / Graphics features"};
        add3DSettings(graphics, sys, gpu);
        report.sections.push_back(std::move(graphics));
    }

    addDisplays(report, sys);
    return report;
}

std::string formatReport(const SystemReport& report)
{
    std::ostringstream out;
    for (const auto& section : report.sections) {
        out << "[" << section.title << "]\n";
        size_t width = 0;
        for (const auto& [k, v] : section.entries)
            width = k.size() > width ? k.size() : width;
        for (const auto& [k, v] : section.entries)
            out << "  " << k << std::string(width - k.size(), ' ') << " : " << v << "\n";
        out << "\n";
    }
    return out.str();
}

} // namespace redline
