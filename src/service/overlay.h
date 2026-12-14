// Performance overlay: a small box in a corner of the screen with the
// metrics the user picked (FPS, GPU, VRAM, CPU, RAM...).
//
// Like the FSR 4 notice it is a topmost, click-through window drawn by the
// tray service; nothing is injected into games. It shows over borderless
// and windowed games, which covers nearly every DX12 and Vulkan game
// today, but not over exclusive fullscreen.
#pragma once

#include <windows.h>

#include <cstdint>

namespace redline {

enum OverlayMetric : uint32_t {
    OVERLAY_FPS = 1u << 0,
    OVERLAY_GPU_USAGE = 1u << 1,
    OVERLAY_GPU_TEMP = 1u << 2,
    OVERLAY_GPU_HOTSPOT = 1u << 3,
    OVERLAY_GPU_POWER = 1u << 4,
    OVERLAY_GPU_CLOCK = 1u << 5,
    OVERLAY_VRAM = 1u << 6,
    OVERLAY_CPU_USAGE = 1u << 7,
    OVERLAY_RAM = 1u << 8,
    OVERLAY_FAN = 1u << 9,
    OVERLAY_FRAMETIME = 1u << 10, // graph, average and 1% low (frametime.h)
    OVERLAY_CPU_TEMP = 1u << 11,  // through PawnIO (cputemp.h)
    OVERLAY_CPU_POWER = 1u << 12, // through PawnIO too
};
constexpr int kOverlayMetricCount = 13;

enum class OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight, TopCenter };

// When the overlay shows. "Games" means while a game fills the screen in
// front (see looksLikeGame in overlay.cpp); the hotkey can still hide or
// show it at any time.
enum class OverlayMode { Off, Games, Always };

struct OverlayConfig {
    OverlayMode mode = OverlayMode::Off;
    OverlayCorner corner = OverlayCorner::TopLeft;
    bool horizontal = false; // one line across instead of a list
    int scalePct = 100;      // size, on top of the monitor's scaling (kScaleMin to kScaleMax)
    int opacityPct = 85;     // the whole box, text included (kOpacityMin to 100)
    uint32_t metrics = OVERLAY_FPS | OVERLAY_GPU_USAGE | OVERLAY_GPU_TEMP | OVERLAY_VRAM | OVERLAY_CPU_USAGE |
                       OVERLAY_RAM;
};

constexpr int kOverlayScaleMin = 70;
constexpr int kOverlayScaleMax = 160;
constexpr int kOverlayOpacityMin = 30;

struct OverlayText {
    // Row labels, in OverlayMetric bit order.
    const wchar_t* labels[kOverlayMetricCount];
    bool decimalComma; // 9,5 GB in Portuguese
};

// Parses the settings value: metric names separated by commas
// ("fps,gpu_usage,vram"). Unknown names are ignored.
uint32_t overlayParseMetrics(const char* list);

void overlayStart(HINSTANCE instance, const OverlayText& text);
void overlaySetConfig(const OverlayConfig& config);
// Hotkey: hides or shows the overlay without changing the saved setting,
// until the setting is changed (or, in "Games" mode, the window in front).
void overlayToggle();
// Whether the quick panel shortcut should do anything: over a game (the
// same test as the "Games" mode), or to close the panel when it's in front.
bool overlayPanelAllowed();
// Where the overlay is on screen, if it is showing on that monitor, so
// the FSR 4 notice can stay clear of it.
bool overlayBounds(HMONITOR monitor, RECT* out);
void overlayStop();

} // namespace redline
