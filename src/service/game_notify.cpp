#include "game_notify.h"

#include <dwmapi.h>
#include <shellscalingapi.h>

#include <cstdio>
#include <cwchar>
#include <filesystem>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "overlay.h"
#include "redline/redline.h"

namespace fs = std::filesystem;

namespace redline {
namespace {

constexpr wchar_t kToastClass[] = L"RedlineGameNotice";
constexpr UINT_PTR kShowTimer = 1;  // delay after the game comes to the front
constexpr UINT_PTR kFadeTimer = 2;  // fade in, hold, fade out
constexpr UINT kShowDelayMs = 4000; // let the game window settle first
constexpr UINT kFadeStepMs = 16;
constexpr int kFadeInSteps = 10;
constexpr int kHoldSteps = 6000 / kFadeStepMs;
constexpr int kFadeOutSteps = 20;
constexpr BYTE kMaxAlpha = 240;

constexpr COLORREF kBackground = RGB(0x20, 0x20, 0x20);
constexpr COLORREF kAccent = RGB(0xE5, 0x34, 0x2B);
constexpr COLORREF kTitleColor = RGB(0xFF, 0xFF, 0xFF);
constexpr COLORREF kBodyColor = RGB(0xC8, 0xC8, 0xC8);

// Sizes in DIPs, scaled to the game's monitor.
constexpr int kWidth = 380;
constexpr int kPadding = 16;
constexpr int kAccentWidth = 4;
constexpr int kMargin = 24;

struct State {
    HINSTANCE instance = nullptr;
    HWND toast = nullptr;
    HWINEVENTHOOK hook = nullptr;
    bool (*enabled)() = nullptr;
    GameNotifyText text{L"AMD FSR 4", L"", L"", L""};

    // Processes already handled, so a game is announced each time it is
    // launched but not every time you alt-tab back to it. Keyed by PID and
    // start time: Windows reuses PIDs, and a new game must not inherit the
    // PID of something seen earlier.
    std::set<std::pair<DWORD, ULONGLONG>> seen;
    ULONGLONG pendingStart = 0;

    // What is waiting to be shown, and where.
    DWORD pendingPid = 0;
    std::wstring pendingExe;
    const wchar_t* body = L"";
    HMONITOR monitor = nullptr;
    UINT dpi = 96;
    int step = 0;
};

State g;

void slog(int32_t level, const char* fmt, const std::wstring& path, int a, int b, int c)
{
    char name[260] = {};
    WideCharToMultiByte(CP_UTF8, 0, fs::path(path).filename().c_str(), -1, name, sizeof(name), nullptr, nullptr);
    char buf[512];
    snprintf(buf, sizeof(buf), fmt, name, a, b, c);
    rl_log_write(level, buf);
}

// Path and start time of a process. Query-limited access is what Task
// Manager uses; anti-cheat drivers allow it, and it does not touch the
// game's memory.
std::wstring processInfo(DWORD pid, ULONGLONG& started)
{
    started = 0;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process)
        return {};
    wchar_t buf[MAX_PATH * 2] = {};
    DWORD size = static_cast<DWORD>(std::size(buf));
    std::wstring path;
    if (QueryFullProcessImageNameW(process, 0, buf, &size))
        path.assign(buf, size);
    FILETIME created{}, exited{}, kernel{}, user{};
    if (GetProcessTimes(process, &created, &exited, &kernel, &user))
        started = (static_cast<ULONGLONG>(created.dwHighDateTime) << 32) | created.dwLowDateTime;
    CloseHandle(process);
    return path;
}

bool hasFile(const fs::path& dir, const wchar_t* name)
{
    std::error_code ec;
    return fs::is_regular_file(dir / name, ec);
}

// Folders where games keep the FidelityFX DLLs: next to the executable
// almost always, sometimes in a folder beside it (bin, plugins) or one
// level up when the executable sits in its own subfolder. Kept shallow so
// a check never walks a whole drive.
std::vector<fs::path> candidateDirs(const fs::path& exeDir)
{
    std::vector<fs::path> dirs{exeDir};
    std::error_code ec;
    int count = 0;
    for (fs::directory_iterator it(exeDir, fs::directory_options::skip_permission_denied, ec), end;
         !ec && it != end && count < 64; it.increment(ec), ++count) {
        if (it->is_directory(ec))
            dirs.push_back(it->path());
    }
    const fs::path parent = exeDir.parent_path();
    if (!parent.empty() && parent != exeDir.root_path())
        dirs.push_back(parent);
    return dirs;
}

int scaled(int dips) { return MulDiv(dips, static_cast<int>(g.dpi), 96); }

HFONT makeFont(int dips, int weight)
{
    return CreateFontW(-scaled(dips), 0, 0, 0, weight, FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                       CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
}

// Lays out the title and body; with measure set it only computes the height.
int layout(HDC dc, bool measure)
{
    const int left = scaled(kAccentWidth + kPadding);
    const int right = scaled(kWidth - kPadding);
    int y = scaled(kPadding - 2);

    HFONT title = makeFont(15, FW_SEMIBOLD);
    HFONT body = makeFont(13, FW_NORMAL);
    HGDIOBJ old = SelectObject(dc, title);
    SetBkMode(dc, TRANSPARENT);

    RECT r{left, y, right, y};
    DrawTextW(dc, g.text.title, -1, &r, DT_CALCRECT | DT_SINGLELINE | DT_NOPREFIX);
    if (!measure) {
        SetTextColor(dc, kTitleColor);
        DrawTextW(dc, g.text.title, -1, &r, DT_SINGLELINE | DT_NOPREFIX);
    }
    y = r.bottom + scaled(4);

    SelectObject(dc, body);
    r = {left, y, right, y};
    DrawTextW(dc, g.body, -1, &r, DT_CALCRECT | DT_WORDBREAK | DT_NOPREFIX);
    r.right = right;
    if (!measure) {
        SetTextColor(dc, kBodyColor);
        DrawTextW(dc, g.body, -1, &r, DT_WORDBREAK | DT_NOPREFIX);
    }
    y = r.bottom + scaled(kPadding);

    SelectObject(dc, old);
    DeleteObject(title);
    DeleteObject(body);
    return y;
}

void paint(HWND hwnd)
{
    PAINTSTRUCT ps;
    HDC dc = BeginPaint(hwnd, &ps);
    RECT client;
    GetClientRect(hwnd, &client);

    HBRUSH bg = CreateSolidBrush(kBackground);
    FillRect(dc, &client, bg);
    DeleteObject(bg);
    RECT bar{0, 0, scaled(kAccentWidth), client.bottom};
    HBRUSH accent = CreateSolidBrush(kAccent);
    FillRect(dc, &bar, accent);
    DeleteObject(accent);

    layout(dc, false);
    EndPaint(hwnd, &ps);
}

void hideToast()
{
    KillTimer(g.toast, kFadeTimer);
    ShowWindow(g.toast, SW_HIDE);
}

void showToast()
{
    MONITORINFO mi{sizeof(mi)};
    if (!GetMonitorInfoW(g.monitor, &mi))
        return;
    UINT dpiX = 96, dpiY = 96;
    if (SUCCEEDED(GetDpiForMonitor(g.monitor, MDT_EFFECTIVE_DPI, &dpiX, &dpiY)))
        g.dpi = dpiX;

    HDC dc = GetDC(g.toast);
    const int height = layout(dc, true);
    ReleaseDC(g.toast, dc);
    const int width = scaled(kWidth);

    // Top-right corner of the monitor the game is on, where AMD Software
    // puts its own notice. rcMonitor, not rcWork: the game covers the taskbar.
    const int x = mi.rcMonitor.right - width - scaled(kMargin);
    int y = mi.rcMonitor.top + scaled(kMargin);
    // The performance overlay can sit in the same corner: go just below it
    // instead of covering it.
    RECT notice{x, y, x + width, y + height}, overlay{}, overlap{};
    if (overlayBounds(g.monitor, &overlay) && IntersectRect(&overlap, &notice, &overlay))
        y = overlay.bottom + scaled(kMargin) / 2;
    SetLayeredWindowAttributes(g.toast, 0, 0, LWA_ALPHA);
    SetWindowPos(g.toast, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    InvalidateRect(g.toast, nullptr, TRUE);
    g.step = 0;
    SetTimer(g.toast, kFadeTimer, kFadeStepMs, nullptr);
}

void fadeTick()
{
    ++g.step;
    BYTE alpha;
    if (g.step <= kFadeInSteps) {
        alpha = static_cast<BYTE>(kMaxAlpha * g.step / kFadeInSteps);
    } else if (g.step <= kFadeInSteps + kHoldSteps) {
        alpha = kMaxAlpha;
    } else if (g.step <= kFadeInSteps + kHoldSteps + kFadeOutSteps) {
        const int out = g.step - kFadeInSteps - kHoldSteps;
        alpha = static_cast<BYTE>(kMaxAlpha * (kFadeOutSteps - out) / kFadeOutSteps);
    } else {
        hideToast();
        return;
    }
    SetLayeredWindowAttributes(g.toast, 0, alpha, LWA_ALPHA);
}

// The game has been in front for a few seconds: decide what to say.
void pendingTick()
{
    KillTimer(g.toast, kShowTimer);
    struct Clear {
        ~Clear() { g.pendingPid = 0; }
    } clear;
    HWND front = GetForegroundWindow();
    DWORD pid = 0;
    GetWindowThreadProcessId(front, &pid);
    if (pid != g.pendingPid || g.pendingPid == 0) {
        // Gone already (a launcher, a splash screen): try again next time.
        g.seen.erase({g.pendingPid, g.pendingStart});
        return;
    }

    // FSR 3.1.0 to 3.1.3 ship one DLL; 3.1.4 and later split the
    // upscaler and frame generation. The driver upgrade is DX12 only.
    bool upscaler = false, framegen = false;
    for (const fs::path& dir : candidateDirs(fs::path(g.pendingExe).parent_path())) {
        const bool combined = hasFile(dir, L"amd_fidelityfx_dx12.dll");
        upscaler = upscaler || combined || hasFile(dir, L"amd_fidelityfx_upscaler_dx12.dll");
        framegen = framegen || combined || hasFile(dir, L"amd_fidelityfx_framegeneration_dx12.dll");
        if (upscaler && framegen)
            break;
    }
    if (!upscaler)
        return;

    int32_t supported = 0, upscalingOn = 0, framegenOn = 0, fgSupported = 0;
    if (rl_feature_get(0, RL_FEATURE_FSR_ML_UPSCALING, &supported, &upscalingOn) != RL_OK || !supported)
        return; // this GPU cannot run FSR 4 through the driver
    rl_feature_get(0, RL_FEATURE_FSR_ML_FRAMEGEN, &fgSupported, &framegenOn);

    slog(RL_LOG_INFO, "game notice: %s has FSR 3.1 (frame generation %d), upgrade %d/%d", g.pendingExe,
         framegen, upscalingOn, framegenOn);
    if (!upscalingOn)
        g.body = g.text.turnedOff;
    else if (framegen && fgSupported && framegenOn)
        g.body = g.text.both;
    else
        g.body = g.text.upscaling;
    g.monitor = MonitorFromWindow(front, MONITOR_DEFAULTTONEAREST);
    showToast();
}

bool skip(const std::wstring& path)
{
    if (path.empty())
        return true;
    const std::wstring name = fs::path(path).filename().wstring();
    // Windows itself and Redline: never games, and the most common
    // foreground windows, so skip them before touching the disk.
    static const wchar_t* const kSkip[] = {L"explorer.exe", L"Redline.exe", L"redline-service.exe",
                                           L"ShellExperienceHost.exe", L"StartMenuExperienceHost.exe",
                                           L"SearchHost.exe", L"ApplicationFrameHost.exe", L"Taskmgr.exe"};
    for (const wchar_t* s : kSkip)
        if (_wcsicmp(name.c_str(), s) == 0)
            return true;
    wchar_t windows[MAX_PATH] = {};
    GetWindowsDirectoryW(windows, MAX_PATH);
    return _wcsnicmp(path.c_str(), windows, wcslen(windows)) == 0;
}

void CALLBACK onForeground(HWINEVENTHOOK, DWORD, HWND hwnd, LONG idObject, LONG, DWORD, DWORD)
{
    if (idObject != OBJID_WINDOW || !hwnd || hwnd == g.toast)
        return;
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == 0 || pid == g.pendingPid)
        return;
    ULONGLONG started = 0;
    std::wstring path = processInfo(pid, started);
    if (skip(path) || g.seen.count({pid, started}))
        return;
    if (g.enabled && !g.enabled())
        return;
    if (g.pendingPid != 0)
        g.seen.erase({g.pendingPid, g.pendingStart}); // replaced before it was checked
    g.seen.insert({pid, started});
    g.pendingPid = pid;
    g.pendingStart = started;
    g.pendingExe = std::move(path);
    SetTimer(g.toast, kShowTimer, kShowDelayMs, nullptr);
}

LRESULT CALLBACK toastProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg) {
    case WM_PAINT:
        paint(hwnd);
        return 0;
    case WM_ERASEBKGND:
        return 1;
    case WM_TIMER:
        if (wp == kShowTimer)
            pendingTick();
        else if (wp == kFadeTimer)
            fadeTick();
        return 0;
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

} // namespace

void gameNotifySetText(const GameNotifyText& text)
{
    g.text = text;
}

void gameNotifyStart(HINSTANCE instance, bool (*enabled)())
{
    g.instance = instance;
    g.enabled = enabled;

    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = toastProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = kToastClass;
    RegisterClassExW(&wc);

    // Click-through and never focused, so it cannot take input or the
    // foreground away from the game.
    g.toast = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                              kToastClass, L"Redline", WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, instance, nullptr);
    if (!g.toast)
        return;
    const DWM_WINDOW_CORNER_PREFERENCE corners = DWMWCP_ROUND; // Windows 11; ignored on 10
    DwmSetWindowAttribute(g.toast, DWMWA_WINDOW_CORNER_PREFERENCE, &corners, sizeof(corners));

    g.hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr, onForeground, 0, 0,
                             WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
}

void gameNotifyRaise()
{
    if (g.toast && IsWindowVisible(g.toast))
        SetWindowPos(g.toast, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}

void gameNotifyStop()
{
    if (g.hook)
        UnhookWinEvent(g.hook);
    if (g.toast)
        DestroyWindow(g.toast);
    g = {};
}

} // namespace redline
