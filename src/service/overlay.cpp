#include "overlay.h"

#include "frametime.h"
#include "game_notify.h"

#include <shellscalingapi.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <cwctype>
#include <iterator>
#include <optional>
#include <string>
#include <vector>

#include "redline/redline.h"

namespace redline {
namespace {

constexpr wchar_t kClass[] = L"RedlineOverlay";
constexpr UINT_PTR kTickTimer = 1;
// The frame time graph moves faster than the once-a-second numbers.
constexpr UINT_PTR kGraphTimer = 2;
constexpr UINT kGraphMs = 100;
constexpr size_t kGraphSamples = 240;
constexpr UINT kTickMs = 1000;

// Programs that go fullscreen without being games: browsers and video
// players showing a film, the Redline app itself. Lower case.
constexpr const wchar_t* kNotGames[] = {
    L"chrome.exe",   L"msedge.exe",     L"firefox.exe",  L"opera.exe",     L"opera_gx.exe",
    L"brave.exe",    L"vivaldi.exe",    L"vlc.exe",      L"mpc-hc64.exe",  L"mpc-be64.exe",
    L"mpv.exe",      L"potplayermini64.exe", L"wmplayer.exe", L"video.ui.exe", L"applicationframehost.exe",
    L"explorer.exe", L"redline.exe",    L"powerpnt.exe", L"discord.exe",   L"obs64.exe",
    // Print Screen's capture layer covers the whole screen for a moment.
    L"screenclippinghost.exe", L"snippingtool.exe",
};

constexpr COLORREF kBackground = RGB(0x14, 0x14, 0x14);
constexpr COLORREF kAccent = RGB(0xE5, 0x34, 0x2B);
constexpr COLORREF kLabelColor = RGB(0xA8, 0xA8, 0xA8);
constexpr COLORREF kValueColor = RGB(0xFF, 0xFF, 0xFF);
constexpr COLORREF kGraphBackground = RGB(0x24, 0x24, 0x24);

// Sizes in DIPs, scaled to the monitor.
constexpr int kWidth = 200;
constexpr int kPadX = 12;
constexpr int kPadY = 8;
constexpr int kRowHeight = 19;
constexpr int kAccentHeight = 2;
constexpr int kMargin = 16;
constexpr int kFontSize = 13;
// Horizontal layout: space between a label and its value, and between
// one metric and the next.
constexpr int kLabelGap = 5;
constexpr int kItemGap = 14;
constexpr int kValueGap = 7;
// Frame time graph: its height in the list, its width in the line.
constexpr int kGraphHeight = 30;
constexpr int kGraphWidth = 72;

// Horizontal layout: metrics grouped by what they measure, each group
// with a colored name, the way game overlays usually do it.
constexpr COLORREF kFpsColor = RGB(0xFF, 0x6B, 0x5A);
constexpr COLORREF kGpuColor = RGB(0x7C, 0xD9, 0x5B);
constexpr COLORREF kCpuColor = RGB(0xF2, 0xC1, 0x4E);
constexpr COLORREF kRamColor = RGB(0xE8, 0x80, 0xD0);

constexpr const char* kMetricNames[kOverlayMetricCount] = {
    "fps", "gpu_usage", "gpu_temp", "gpu_hotspot", "gpu_power", "gpu_clock", "vram", "cpu_usage", "ram", "fan",
    "frametime", "cpu_temp", "cpu_power",
};

struct Row {
    uint32_t metric;
    const wchar_t* label;
    std::wstring value;
};

// One group of the horizontal layout: "GPU 99% 78 °C 4,9 / 15,9 GB".
struct Item {
    const wchar_t* name;
    COLORREF color;
    struct Part {
        const wchar_t* label; // only where the value alone is ambiguous
        std::wstring value;
        bool graph = false;   // the frame time graph instead of text
    };
    std::vector<Part> parts;
};

struct State {
    HWND hwnd = nullptr;
    OverlayConfig config;
    OverlayText text{};
    std::optional<bool> sessionVisible; // set by the hotkey
    DWORD sessionPid = 0;               // the process in front when it was pressed
    HWND lastFront = nullptr;
    DWORD lastFrontPid = 0;
    bool panelInFront = false; // the quick panel has focus
    RECT placed{};                      // where the box was last put
    UINT dpi = 96;
    std::vector<Row> rows;
    std::vector<float> graph; // latest frame times for the graph, in ms
    // Horizontal layout: the widest each metric has been, so the box only
    // grows and doesn't change size every second as the numbers change.
    // Measured again when the metrics or the size on screen change.
    std::vector<int> itemWidths;
    uint64_t widthsFor = 0;

    // CPU usage is the busy share of the time between two samples.
    ULONGLONG lastIdle = 0, lastKernel = 0, lastUser = 0;
    int32_t vramTotalMb = 0;
};

State g;

ULONGLONG toU64(const FILETIME& t) { return (static_cast<ULONGLONG>(t.dwHighDateTime) << 32) | t.dwLowDateTime; }

// The monitor's scaling times the overlay's own size setting.
int scaled(int dips) { return MulDiv(dips, static_cast<int>(g.dpi) * g.config.scalePct, 96 * 100); }

std::wstring lowerName(const std::wstring& path)
{
    std::wstring name = path.substr(path.find_last_of(L"\\/") + 1);
    for (wchar_t& c : name)
        c = static_cast<wchar_t>(towlower(c));
    return name;
}

// The quick panel (PanelWindow.xaml.cs): Redline.exe's always-on-top
// window. The app's main window isn't always on top.
bool isQuickPanel(HWND window, DWORD pid)
{
    if (!window || !(GetWindowLongW(window, GWL_EXSTYLE) & WS_EX_TOPMOST))
        return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process)
        return false;
    wchar_t path[MAX_PATH * 2] = {};
    DWORD size = static_cast<DWORD>(std::size(path));
    bool panel = false;
    if (QueryFullProcessImageNameW(process, 0, path, &size)) {
        const wchar_t* name = wcsrchr(path, L'\\');
        panel = _wcsicmp(name ? name + 1 : path, L"Redline.exe") == 0;
    }
    CloseHandle(process);
    return panel;
}

// A game, for the "Games" mode: the window in front covers its whole
// monitor (borderless or fullscreen, which is how nearly every game runs)
// and does not belong to the desktop, a browser or a video player. A game
// in a normal window is not picked up; the hotkey covers that case.
bool looksLikeGame(HWND front)
{
    if (!front || front == g.hwnd || !IsWindowVisible(front) || IsIconic(front))
        return false;
    wchar_t cls[64] = {};
    GetClassNameW(front, cls, 64);
    if (wcscmp(cls, L"Progman") == 0 || wcscmp(cls, L"WorkerW") == 0 || wcscmp(cls, L"Shell_TrayWnd") == 0)
        return false;

    RECT window{};
    MONITORINFO mi{sizeof(mi)};
    if (!GetWindowRect(front, &window) ||
        !GetMonitorInfoW(MonitorFromWindow(front, MONITOR_DEFAULTTONEAREST), &mi))
        return false;
    const RECT& m = mi.rcMonitor;
    if (window.left > m.left || window.top > m.top || window.right < m.right || window.bottom < m.bottom)
        return false;

    DWORD pid = 0;
    GetWindowThreadProcessId(front, &pid);
    if (pid == GetCurrentProcessId())
        return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process)
        return true; // cannot tell (a protected game, often): fullscreen is enough
    wchar_t path[MAX_PATH * 2] = {};
    DWORD size = static_cast<DWORD>(std::size(path));
    const bool named = QueryFullProcessImageNameW(process, 0, path, &size) != FALSE;
    CloseHandle(process);
    if (!named)
        return true;
    const std::wstring full(path, size);
    const std::wstring name = lowerName(full);
    for (const wchar_t* skip : kNotGames)
        if (name == skip)
            return false;
    // Nothing under the Windows folder is a game: the Start menu, the lock
    // screen and other parts of Windows that can cover the screen.
    wchar_t windows[MAX_PATH] = {};
    const UINT length = GetWindowsDirectoryW(windows, MAX_PATH);
    if (length > 0 && length < MAX_PATH && full.size() > length && _wcsnicmp(full.c_str(), windows, length) == 0 &&
        full[length] == L'\\')
        return false;
    return true;
}

bool visible()
{
    if (g.config.metrics == 0)
        return false;
    HWND front = GetForegroundWindow();
    if (front != g.lastFront) {
        g.lastFront = front;
        g.lastFrontPid = 0;
        GetWindowThreadProcessId(front, &g.lastFrontPid);
        g.panelInFront = isQuickPanel(front, g.lastFrontPid);
        // In "Games" mode the hotkey's choice is about the game it was
        // pressed in: it lasts through the Start menu, alt-tab or the quick
        // panel in between, and another game starts over.
        if (g.config.mode == OverlayMode::Games && g.sessionVisible && g.lastFrontPid != g.sessionPid &&
            looksLikeGame(front))
            g.sessionVisible.reset();
    }
    // The quick panel shows the same numbers, and both are always on top:
    // the overlay steps aside while it is open, whatever the mode or the
    // hotkey says, and comes back with the game.
    if (g.panelInFront)
        return false;
    // In the other modes the choice stands until pressed again, so showing
    // it from the desktop does not undo itself at the next click elsewhere.
    if (g.sessionVisible && (g.config.mode != OverlayMode::Games || g.lastFrontPid == g.sessionPid))
        return *g.sessionVisible;
    switch (g.config.mode) {
    case OverlayMode::Always:
        return true;
    case OverlayMode::Games:
        return looksLikeGame(front);
    default:
        return false;
    }
}

// Whether to keep checking every second while hidden: in "Games" mode to
// notice a game coming to the front.
bool watching() { return g.config.mode != OverlayMode::Off || g.sessionVisible.value_or(false); }

std::optional<double> cpuUsage()
{
    FILETIME idle, kernel, user;
    if (!GetSystemTimes(&idle, &kernel, &user))
        return std::nullopt;
    const ULONGLONG i = toU64(idle), k = toU64(kernel), u = toU64(user);
    std::optional<double> pct;
    if (g.lastKernel != 0) {
        // Kernel time includes idle time.
        const ULONGLONG total = (k - g.lastKernel) + (u - g.lastUser);
        const ULONGLONG busy = total - (i - g.lastIdle);
        if (total > 0)
            pct = 100.0 * static_cast<double>(busy) / static_cast<double>(total);
    }
    g.lastIdle = i;
    g.lastKernel = k;
    g.lastUser = u;
    return pct;
}

std::wstring number(double value, int decimals)
{
    wchar_t buf[32];
    swprintf(buf, 32, L"%.*f", decimals, value);
    if (g.text.decimalComma)
        for (wchar_t* c = buf; *c; ++c)
            if (*c == L'.')
                *c = L',';
    return buf;
}

std::wstring gigabytes(double usedMb, double totalMb)
{
    std::wstring s = number(usedMb / 1024.0, 1);
    if (totalMb > 0)
        s += L" / " + number(totalMb / 1024.0, 1);
    return s + L" GB";
}

// Reads every metric the user picked. A value that cannot be read right
// now shows as a dash instead of dropping the row, so the box does not
// jump around (FPS with no game running, for one).
void sample()
{
    const uint32_t want = g.config.metrics;
    g.rows.clear();

    rl_metrics m{};
    const bool gpuOk = rl_metrics_get(0, &m) == RL_OK;
    auto has = [&](uint32_t flag) { return gpuOk && (m.valid & flag); };
    const std::wstring dash = L"—";

    // Sample CPU every tick even when hidden from the list, so the first
    // value after enabling it covers a full second.
    const std::optional<double> cpu = cpuUsage();

    auto add = [&](uint32_t metric, std::wstring value) {
        int index = 0;
        while ((1u << index) != metric)
            ++index;
        g.rows.push_back({metric, g.text.labels[index], std::move(value)});
    };

    // Frame by frame, from the helper, when it runs (frametime.h).
    FrameStats frames;
    const bool haveFrames = (want & (OVERLAY_FPS | OVERLAY_FRAMETIME)) && frameStatsRead(kGraphSamples, frames);
    if (want & OVERLAY_FPS) {
        // The driver's count first; the helper's where the driver has none.
        int32_t fps = 0;
        if (rl_fps_get(&fps) == RL_OK)
            add(OVERLAY_FPS, std::to_wstring(fps));
        else if (haveFrames && frames.averageMs > 0)
            add(OVERLAY_FPS, std::to_wstring(std::lround(1000.0 / frames.averageMs)));
        else
            add(OVERLAY_FPS, dash);
    }
    if (want & OVERLAY_FRAMETIME) {
        add(OVERLAY_FRAMETIME, haveFrames ? number(frames.averageMs, 1) + L" ms \u00B7 1% " +
                                                std::to_wstring(std::lround(frames.low1Fps))
                                          : dash);
        g.graph = haveFrames ? std::move(frames.recent) : std::vector<float>{};
    }
    if (want & OVERLAY_GPU_USAGE)
        add(OVERLAY_GPU_USAGE, has(RL_METRIC_USAGE) ? number(m.usage_pct, 0) + L"%" : dash);
    if (want & OVERLAY_GPU_TEMP)
        add(OVERLAY_GPU_TEMP, has(RL_METRIC_TEMP) ? number(m.temp_c, 0) + L" °C" : dash);
    if (want & OVERLAY_GPU_HOTSPOT)
        add(OVERLAY_GPU_HOTSPOT, has(RL_METRIC_HOTSPOT) ? number(m.hotspot_c, 0) + L" °C" : dash);
    if (want & OVERLAY_GPU_POWER)
        add(OVERLAY_GPU_POWER, has(RL_METRIC_POWER) ? number(m.board_power_w, 0) + L" W" : dash);
    if (want & OVERLAY_GPU_CLOCK)
        add(OVERLAY_GPU_CLOCK, has(RL_METRIC_CLOCK) ? std::to_wstring(m.clock_mhz) + L" MHz" : dash);
    if (want & OVERLAY_VRAM) {
        if (g.vramTotalMb == 0)
            rl_gpu_vram_total(0, &g.vramTotalMb);
        add(OVERLAY_VRAM, has(RL_METRIC_VRAM) ? gigabytes(m.vram_used_mb, g.vramTotalMb) : dash);
    }
    if (want & OVERLAY_CPU_USAGE)
        add(OVERLAY_CPU_USAGE, cpu ? number(*cpu, 0) + L"%" : dash);
    if (want & OVERLAY_CPU_TEMP) {
        double celsius = 0;
        add(OVERLAY_CPU_TEMP, cpuTempRead(celsius) ? number(celsius, 0) + L" °C" : dash);
    }
    if (want & OVERLAY_CPU_POWER) {
        double watts = 0;
        add(OVERLAY_CPU_POWER, cpuPowerRead(watts) ? number(watts, 0) + L" W" : dash);
    }
    if (want & OVERLAY_RAM) {
        MEMORYSTATUSEX mem{sizeof(mem)};
        if (GlobalMemoryStatusEx(&mem)) {
            const double totalMb = static_cast<double>(mem.ullTotalPhys) / (1024.0 * 1024.0);
            const double usedMb = totalMb - static_cast<double>(mem.ullAvailPhys) / (1024.0 * 1024.0);
            add(OVERLAY_RAM, gigabytes(usedMb, totalMb));
        } else {
            add(OVERLAY_RAM, dash);
        }
    }
    if (want & OVERLAY_FAN)
        add(OVERLAY_FAN, has(RL_METRIC_FAN) ? std::to_wstring(m.fan_rpm) + L" RPM" : dash);
}

HFONT makeFont(int weight)
{
    return CreateFontW(-scaled(kFontSize), 0, 0, 0, weight, FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                       CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
}

// The rows as groups for the horizontal layout, in a fixed order.
std::vector<Item> items()
{
    std::vector<Item> out;
    auto group = [&](const wchar_t* name, COLORREF color) -> Item& {
        for (Item& item : out)
            if (wcscmp(item.name, name) == 0)
                return item;
        out.push_back({name, color, {}});
        return out.back();
    };
    for (const Row& row : g.rows) {
        switch (row.metric) {
        case OVERLAY_FPS:
            group(L"FPS", kFpsColor).parts.push_back({nullptr, row.value});
            break;
        case OVERLAY_FRAMETIME: {
            Item& fps = group(L"FPS", kFpsColor);
            fps.parts.push_back({nullptr, L"", true});
            fps.parts.push_back({nullptr, row.value});
            break;
        }
        case OVERLAY_CPU_USAGE:
        case OVERLAY_CPU_TEMP:
        case OVERLAY_CPU_POWER:
            group(L"CPU", kCpuColor).parts.push_back({nullptr, row.value});
            break;
        case OVERLAY_RAM:
            group(L"RAM", kRamColor).parts.push_back({nullptr, row.value});
            break;
        default: {
            // Values that need their name: two temperatures side by side, and
            // the memory, which right after a temperature reads as part of it.
            const bool named = row.metric == OVERLAY_GPU_HOTSPOT || row.metric == OVERLAY_VRAM;
            group(L"GPU", kGpuColor).parts.push_back({named ? row.label : nullptr, row.value});
            break;
        }
        }
    }
    return out;
}

int textWidth(HDC dc, HFONT font, const wchar_t* text, int length)
{
    SIZE size{};
    HGDIOBJ old = SelectObject(dc, font);
    GetTextExtentPoint32W(dc, text, length, &size);
    SelectObject(dc, old);
    return size.cx;
}

int itemWidth(HDC dc, HFONT labelFont, HFONT valueFont, const Item& item)
{
    int width = textWidth(dc, valueFont, item.name, static_cast<int>(wcslen(item.name)));
    for (const Item::Part& part : item.parts) {
        width += scaled(part.label ? kValueGap : kLabelGap);
        if (part.graph) {
            width += scaled(kGraphWidth);
            continue;
        }
        if (part.label)
            width += textWidth(dc, labelFont, part.label, static_cast<int>(wcslen(part.label))) + scaled(kLabelGap);
        width += textWidth(dc, valueFont, part.value.c_str(), static_cast<int>(part.value.size()));
    }
    return width;
}

// Horizontal layout: how wide each group needs to be, never less than it
// has been since the metrics or the DPI last changed.
void measureItems()
{
    const std::vector<Item> groups = items();
    // Measured again when the size on screen or the metrics change.
    const uint64_t key = (static_cast<uint64_t>(g.dpi * g.config.scalePct) << 32) | g.config.metrics;
    if (key != g.widthsFor || g.itemWidths.size() != groups.size()) {
        g.itemWidths.assign(groups.size(), 0);
        g.widthsFor = key;
    }
    HDC dc = GetDC(nullptr);
    HFONT labelFont = makeFont(FW_NORMAL);
    HFONT valueFont = makeFont(FW_SEMIBOLD);
    for (size_t i = 0; i < groups.size(); ++i)
        g.itemWidths[i] = std::max(g.itemWidths[i], itemWidth(dc, labelFont, valueFont, groups[i]));
    DeleteObject(labelFont);
    DeleteObject(valueFont);
    ReleaseDC(nullptr, dc);
}

// The latest frame times as a line, newest at the right, scaled so the
// tallest spike fits; a smooth game draws a flat line, a stutter a spike.
void drawGraph(HDC dc, RECT r)
{
    HBRUSH back = CreateSolidBrush(kGraphBackground);
    FillRect(dc, &r, back);
    DeleteObject(back);
    const size_t n = g.graph.size();
    const int w = r.right - r.left, h = r.bottom - r.top;
    if (n < 2 || w < 2 || h < 2)
        return;
    // A steady game sits in the middle (twice the average frame time on
    // top), so spikes have room to stand out; a bigger spike raises it.
    float sum = 0, tallest = 0;
    for (float v : g.graph) {
        sum += v;
        tallest = std::max(tallest, v);
    }
    const float top = std::max({1000.0f / 60.0f, 2.0f * sum / static_cast<float>(n), tallest * 1.1f});
    std::vector<POINT> points(n);
    const size_t offset = kGraphSamples > n ? kGraphSamples - n : 0;
    for (size_t i = 0; i < n; ++i) {
        const double x = static_cast<double>(offset + i) * (w - 1) / static_cast<double>(kGraphSamples - 1);
        const double y = static_cast<double>(g.graph[i]) / top * (h - 1);
        points[i] = {r.left + static_cast<LONG>(x), r.bottom - 1 - static_cast<LONG>(y)};
    }
    HPEN pen = CreatePen(PS_SOLID, std::max(1, scaled(1)), kFpsColor);
    HGDIOBJ old = SelectObject(dc, pen);
    Polyline(dc, points.data(), static_cast<int>(n));
    SelectObject(dc, old);
    DeleteObject(pen);
}

void paint(HWND hwnd)
{
    PAINTSTRUCT ps;
    HDC target = BeginPaint(hwnd, &ps);
    RECT client;
    GetClientRect(hwnd, &client);

    // Draw off screen and copy once, so the once-a-second update does not
    // flicker.
    HDC dc = CreateCompatibleDC(target);
    HBITMAP bitmap = CreateCompatibleBitmap(target, client.right, client.bottom);
    HGDIOBJ oldBitmap = SelectObject(dc, bitmap);

    HBRUSH bg = CreateSolidBrush(kBackground);
    FillRect(dc, &client, bg);
    DeleteObject(bg);
    // The red line tops the vertical box only; the single line is plain,
    // like other game overlays.
    if (!g.config.horizontal) {
        RECT bar{0, 0, client.right, scaled(kAccentHeight)};
        HBRUSH accent = CreateSolidBrush(kAccent);
        FillRect(dc, &bar, accent);
        DeleteObject(accent);
    }

    HFONT labelFont = makeFont(FW_NORMAL);
    HFONT valueFont = makeFont(FW_SEMIBOLD);
    SetBkMode(dc, TRANSPARENT);
    int y = scaled((g.config.horizontal ? 0 : kAccentHeight) + kPadY);
    if (g.config.horizontal) {
        // Group name in its color, then the values, group after group,
        // each in its own slot.
        const std::vector<Item> groups = items();
        const int top = y, bottom = y + scaled(kRowHeight);
        int slot = scaled(kPadX);
        for (size_t i = 0; i < groups.size() && i < g.itemWidths.size(); ++i) {
            const Item& item = groups[i];
            int x = slot;
            auto draw = [&](const wchar_t* text, int length, HFONT font, COLORREF color) {
                SelectObject(dc, font);
                SetTextColor(dc, color);
                RECT r{x, top, client.right, bottom};
                DrawTextW(dc, text, length, &r, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
                x += textWidth(dc, font, text, length);
            };
            draw(item.name, static_cast<int>(wcslen(item.name)), valueFont, item.color);
            for (const Item::Part& part : item.parts) {
                x += scaled(part.label ? kValueGap : kLabelGap);
                if (part.graph) {
                    drawGraph(dc, RECT{x, top + scaled(3), x + scaled(kGraphWidth), bottom - scaled(3)});
                    x += scaled(kGraphWidth);
                    continue;
                }
                if (part.label) {
                    draw(part.label, static_cast<int>(wcslen(part.label)), labelFont, kLabelColor);
                    x += scaled(kLabelGap);
                }
                draw(part.value.c_str(), static_cast<int>(part.value.size()), valueFont, kValueColor);
            }
            slot += g.itemWidths[i] + scaled(kItemGap);
        }
    }
    for (const Row& row : g.rows) {
        if (g.config.horizontal)
            break;
        RECT r{scaled(kPadX), y, client.right - scaled(kPadX), y + scaled(kRowHeight)};
        SelectObject(dc, labelFont);
        SetTextColor(dc, kLabelColor);
        DrawTextW(dc, row.label, -1, &r, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
        SelectObject(dc, valueFont);
        SetTextColor(dc, kValueColor);
        DrawTextW(dc, row.value.c_str(), -1, &r, DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
        y += scaled(kRowHeight);
        // The frame time graph gets its own strip under its numbers.
        if (row.metric == OVERLAY_FRAMETIME) {
            drawGraph(dc, RECT{scaled(kPadX), y, client.right - scaled(kPadX), y + scaled(kGraphHeight) - scaled(4)});
            y += scaled(kGraphHeight);
        }
    }

    BitBlt(target, 0, 0, client.right, client.bottom, dc, 0, 0, SRCCOPY);
    SelectObject(dc, oldBitmap);
    DeleteObject(bitmap);
    DeleteDC(dc);
    DeleteObject(labelFont);
    DeleteObject(valueFont);
    EndPaint(hwnd, &ps);
}

// Puts the box in the chosen corner of the monitor the user is looking
// at (the one with the window in front), above everything else.
void place()
{
    HMONITOR monitor = MonitorFromWindow(GetForegroundWindow(), MONITOR_DEFAULTTOPRIMARY);
    MONITORINFO mi{sizeof(mi)};
    if (!GetMonitorInfoW(monitor, &mi))
        return;
    UINT dpiX = 96, dpiY = 96;
    if (SUCCEEDED(GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &dpiX, &dpiY)))
        g.dpi = dpiX;

    int width = scaled(kWidth);
    int height = scaled(kAccentHeight + 2 * kPadY) + scaled(kRowHeight) * static_cast<int>(g.rows.size());
    if (std::any_of(g.rows.begin(), g.rows.end(), [](const Row& r) { return r.metric == OVERLAY_FRAMETIME; }))
        height += scaled(kGraphHeight);
    if (g.config.horizontal) {
        measureItems();
        const size_t groups = g.itemWidths.size();
        width = scaled(2 * kPadX) + scaled(kItemGap) * static_cast<int>(groups > 0 ? groups - 1 : 0);
        for (int w : g.itemWidths)
            width += w;
        height = scaled(2 * kPadY + kRowHeight);
    }
    const RECT& area = mi.rcMonitor; // games cover the taskbar
    const OverlayCorner corner = g.config.corner;
    const bool left = corner == OverlayCorner::TopLeft || corner == OverlayCorner::BottomLeft;
    const bool top = corner == OverlayCorner::TopLeft || corner == OverlayCorner::TopRight || corner == OverlayCorner::TopCenter;
    // Top center sits right at the edge, where a single line reads best.
    const int x = corner == OverlayCorner::TopCenter ? area.left + (area.right - area.left - width) / 2
                  : left                             ? area.left + scaled(kMargin)
                                                     : area.right - width - scaled(kMargin);
    const int y = corner == OverlayCorner::TopCenter ? area.top
                  : top                              ? area.top + scaled(kMargin)
                                                     : area.bottom - height - scaled(kMargin);
    // Moved only when something changed. Every SetWindowPos makes Windows
    // re-check the window under the mouse, which can bring a game's hidden
    // cursor back for a moment, so a box that sits still is left alone.
    // Brought to the top when it appears; after that it keeps its place,
    // so it does not climb over the FSR 4 notice, shown later above it.
    const RECT wanted{x, y, x + width, y + height};
    const bool shown = IsWindowVisible(g.hwnd) != FALSE;
    if (shown && EqualRect(&wanted, &g.placed))
        return;
    g.placed = wanted;
    SetWindowPos(g.hwnd, HWND_TOPMOST, x, y, width, height,
                 SWP_NOACTIVATE | SWP_SHOWWINDOW | (shown ? SWP_NOZORDER : 0));
    // Coming up to the top can put the box over an FSR 4 notice that is
    // already showing; the notice goes back above it.
    if (!shown)
        gameNotifyRaise();
}

void refresh()
{
    if (!g.hwnd)
        return;
    if (!visible()) {
        ShowWindow(g.hwnd, SW_HIDE);
        KillTimer(g.hwnd, kGraphTimer);
        if (watching())
            SetTimer(g.hwnd, kTickTimer, kTickMs, nullptr);
        else
            KillTimer(g.hwnd, kTickTimer);
        return;
    }
    // The driver calls run on the service's only thread; AMD notes the FPS
    // query can take a while, so note it if a sample gets slow.
    const ULONGLONG started = GetTickCount64();
    sample();
    static int slowReports = 0;
    if (const ULONGLONG took = GetTickCount64() - started; took > 250 && slowReports < 5) {
        ++slowReports; // a few are enough to see it, without filling the log
        char buf[96];
        snprintf(buf, sizeof(buf), "overlay: reading metrics took %llu ms", took);
        rl_log_write(RL_LOG_WARN, buf);
    }
    place();
    InvalidateRect(g.hwnd, nullptr, FALSE);
    SetTimer(g.hwnd, kTickTimer, kTickMs, nullptr);
    if (g.config.metrics & OVERLAY_FRAMETIME)
        SetTimer(g.hwnd, kGraphTimer, kGraphMs, nullptr);
    else
        KillTimer(g.hwnd, kGraphTimer);
}

// Between the once-a-second updates, only the graph moves: read the frame
// times again and redraw, without touching the window's place or size.
void refreshGraph()
{
    FrameStats frames;
    g.graph = frameStatsRead(kGraphSamples, frames) ? std::move(frames.recent) : std::vector<float>{};
    InvalidateRect(g.hwnd, nullptr, FALSE);
}

LRESULT CALLBACK proc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg) {
    case WM_PAINT:
        paint(hwnd);
        return 0;
    case WM_ERASEBKGND:
        return 1;
    case WM_TIMER:
        if (wp == kTickTimer)
            refresh();
        else if (wp == kGraphTimer)
            refreshGraph();
        return 0;
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

} // namespace

uint32_t overlayParseMetrics(const char* list)
{
    uint32_t mask = 0;
    std::string all(list ? list : "");
    size_t start = 0;
    while (start <= all.size()) {
        size_t end = all.find(',', start);
        if (end == std::string::npos)
            end = all.size();
        std::string name = all.substr(start, end - start);
        while (!name.empty() && name.front() == ' ')
            name.erase(name.begin());
        while (!name.empty() && name.back() == ' ')
            name.pop_back();
        for (int i = 0; i < kOverlayMetricCount; ++i)
            if (name == kMetricNames[i])
                mask |= 1u << i;
        start = end + 1;
    }
    return mask;
}

void overlayStart(HINSTANCE instance, const OverlayText& text)
{
    g.text = text;
    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = proc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = kClass;
    RegisterClassExW(&wc);

    // Click-through and never focused, so the game keeps the mouse,
    // keyboard and foreground.
    g.hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                             kClass, L"Redline overlay", WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, instance, nullptr);
    if (g.hwnd)
        SetLayeredWindowAttributes(g.hwnd, 0, static_cast<BYTE>(g.config.opacityPct * 255 / 100), LWA_ALPHA);
}

void overlaySetConfig(const OverlayConfig& config)
{
    const bool changedMode = config.mode != g.config.mode;
    const bool changedOpacity = config.opacityPct != g.config.opacityPct;
    g.config = config;
    g.config.scalePct = std::clamp(g.config.scalePct, kOverlayScaleMin, kOverlayScaleMax);
    g.config.opacityPct = std::clamp(g.config.opacityPct, kOverlayOpacityMin, 100);
    if (changedOpacity && g.hwnd)
        SetLayeredWindowAttributes(g.hwnd, 0, static_cast<BYTE>(g.config.opacityPct * 255 / 100), LWA_ALPHA);
    if (changedMode)
        g.sessionVisible.reset(); // the setting wins again once it is changed
    refresh();
}

void overlayToggle()
{
    const bool now = visible(); // also notes the window in front
    // With the quick panel open the overlay is away anyway, and the panel
    // has the overlay's own settings: the hotkey waits for the game.
    if (g.panelInFront)
        return;
    g.sessionVisible = !now;
    g.sessionPid = g.lastFrontPid;
    rl_log_write(RL_LOG_INFO, *g.sessionVisible ? "overlay shown (hotkey)" : "overlay hidden (hotkey)");
    refresh();
}

bool overlayPanelAllowed()
{
    HWND front = GetForegroundWindow();
    DWORD pid = 0;
    GetWindowThreadProcessId(front, &pid);
    return isQuickPanel(front, pid) || looksLikeGame(front);
}

bool overlayBounds(HMONITOR monitor, RECT* out)
{
    if (!g.hwnd || !out || !IsWindowVisible(g.hwnd))
        return false;
    if (MonitorFromWindow(g.hwnd, MONITOR_DEFAULTTONULL) != monitor)
        return false;
    return GetWindowRect(g.hwnd, out) != FALSE;
}

void overlayStop()
{
    if (g.hwnd)
        DestroyWindow(g.hwnd);
    g = {};
}

} // namespace redline
