// redline-service: small tray process that keeps the user's tuning
// profile applied. It applies the profile at logon, watches for the GPU
// falling back to factory settings (driver timeout, sleep, driver update)
// and reapplies it, and launches the Redline app on demand.

#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>

#include <cwchar>
#include <filesystem>
#include <string>

#include "redline/redline.h"
#include "resource.h"

namespace fs = std::filesystem;

namespace {

constexpr wchar_t kWindowClass[] = L"RedlineServiceWindow";
constexpr wchar_t kMutexName[] = L"Local\\RedlineService";
constexpr wchar_t kRunKey[] = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
constexpr wchar_t kRunValue[] = L"Redline";

constexpr UINT WM_TRAY = WM_APP + 1;
constexpr UINT_PTR kWatchTimer = 1;
constexpr UINT_PTR kStableTimer = 2;
constexpr UINT kWatchIntervalMs = 5000;
// If the system survives this long after applying, the profile is
// considered stable and the crash guard is cleared.
constexpr UINT kStableAfterMs = 90000;
constexpr ULONGLONG kReapplyCooldownMs = 30000;

enum MenuId : UINT {
    ID_OPEN = 100,
    ID_REAPPLY,
    ID_RESET,
    ID_AUTOSTART,
    ID_EXIT,
};

struct App {
    HINSTANCE instance = nullptr;
    HWND hwnd = nullptr;
    UINT taskbarCreated = 0;
    NOTIFYICONDATAW icon{};
    bool coreReady = false;
    ULONGLONG lastReapply = 0;
    fs::path dataDir;
    fs::path profilePath;
    fs::path pendingPath;
};

App g_app;

fs::path exeDir()
{
    wchar_t buf[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, buf, MAX_PATH);
    return fs::path(buf).parent_path();
}

fs::path appDataDir()
{
    PWSTR raw = nullptr;
    fs::path dir;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_RoamingAppData, 0, nullptr, &raw))) {
        dir = fs::path(raw) / L"Redline";
        CoTaskMemFree(raw);
    }
    return dir;
}

void notify(const wchar_t* title, const wchar_t* text, DWORD flags = NIIF_INFO)
{
    NOTIFYICONDATAW n = g_app.icon;
    n.uFlags = NIF_INFO;
    n.dwInfoFlags = flags;
    wcsncpy_s(n.szInfoTitle, title, _TRUNCATE);
    wcsncpy_s(n.szInfo, text, _TRUNCATE);
    Shell_NotifyIconW(NIM_MODIFY, &n);
}

void addTrayIcon()
{
    NOTIFYICONDATAW& n = g_app.icon;
    n = {};
    n.cbSize = sizeof(n);
    n.hWnd = g_app.hwnd;
    n.uID = 1;
    n.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP | NIF_SHOWTIP;
    n.uCallbackMessage = WM_TRAY;
    n.hIcon = static_cast<HICON>(LoadImageW(g_app.instance, MAKEINTRESOURCEW(IDI_APP), IMAGE_ICON,
                                            GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0));
    wcsncpy_s(n.szTip, L"Redline", _TRUNCATE);
    Shell_NotifyIconW(NIM_ADD, &n);
    n.uVersion = NOTIFYICON_VERSION_4;
    Shell_NotifyIconW(NIM_SETVERSION, &n);
}

bool autostartEnabled()
{
    wchar_t value[MAX_PATH * 2] = {};
    DWORD size = sizeof(value);
    return RegGetValueW(HKEY_CURRENT_USER, kRunKey, kRunValue, RRF_RT_REG_SZ, nullptr, value, &size)
        == ERROR_SUCCESS;
}

void setAutostart(bool enable)
{
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, kRunKey, 0, KEY_SET_VALUE, &key) != ERROR_SUCCESS)
        return;
    if (enable) {
        wchar_t exe[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        const std::wstring cmd = L"\"" + std::wstring(exe) + L"\" --startup";
        RegSetValueExW(key, kRunValue, 0, REG_SZ, reinterpret_cast<const BYTE*>(cmd.c_str()),
                       static_cast<DWORD>((cmd.size() + 1) * sizeof(wchar_t)));
    } else {
        RegDeleteValueW(key, kRunValue);
    }
    RegCloseKey(key);
}

bool hasProfile()
{
    std::error_code ec;
    return fs::exists(g_app.profilePath, ec);
}

rl_status applyProfile()
{
    if (!g_app.coreReady || !hasProfile())
        return RL_E_NOT_INITIALIZED;
    return rl_profile_apply(g_app.profilePath.c_str());
}

// Crash guard: a marker file is written before applying the profile at
// logon and removed once the system has run stably for a while. If the
// marker is still there on the next logon, the last apply most likely
// crashed or hung the machine, so the profile is not applied again.
void startupApply()
{
    std::error_code ec;
    if (fs::exists(g_app.pendingPath, ec)) {
        fs::remove(g_app.pendingPath, ec);
        notify(L"Redline", L"The previous session did not finish cleanly after applying your profile. "
                           L"Tuning was left at stock settings.",
               NIIF_WARNING);
        return;
    }

    int32_t enabled = 0;
    if (!hasProfile() || rl_profile_apply_on_startup(g_app.profilePath.c_str(), &enabled) != RL_OK || !enabled)
        return;

    fs::create_directories(g_app.dataDir, ec);
    HANDLE marker = CreateFileW(g_app.pendingPath.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                                FILE_ATTRIBUTE_NORMAL, nullptr);
    if (marker != INVALID_HANDLE_VALUE)
        CloseHandle(marker);

    if (applyProfile() == RL_OK)
        SetTimer(g_app.hwnd, kStableTimer, kStableAfterMs, nullptr);
    else
        fs::remove(g_app.pendingPath, ec);
}

void watchTick()
{
    if (!g_app.coreReady || !hasProfile())
        return;
    if (GetTickCount64() - g_app.lastReapply < kReapplyCooldownMs)
        return;
    int32_t needed = 0;
    if (rl_profile_needs_reapply(g_app.profilePath.c_str(), &needed) != RL_OK || !needed)
        return;
    g_app.lastReapply = GetTickCount64();
    if (applyProfile() == RL_OK)
        notify(L"Redline", L"The driver reset your tuning. Your profile was applied again.");
}

void openApp()
{
    const fs::path exe = exeDir() / L"Redline.exe";
    ShellExecuteW(nullptr, L"open", exe.c_str(), nullptr, exeDir().c_str(), SW_SHOWNORMAL);
}

void showMenu()
{
    HMENU menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING, ID_OPEN, L"Open Redline");
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    const UINT tuningFlags = (g_app.coreReady && hasProfile()) ? MF_STRING : MF_STRING | MF_GRAYED;
    AppendMenuW(menu, tuningFlags, ID_REAPPLY, L"Apply profile");
    AppendMenuW(menu, g_app.coreReady ? MF_STRING : MF_STRING | MF_GRAYED, ID_RESET, L"Reset tuning to stock");
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(menu, MF_STRING | (autostartEnabled() ? MF_CHECKED : 0), ID_AUTOSTART, L"Start with Windows");
    AppendMenuW(menu, MF_STRING, ID_EXIT, L"Exit");
    SetMenuDefaultItem(menu, ID_OPEN, FALSE);

    POINT pt;
    GetCursorPos(&pt);
    SetForegroundWindow(g_app.hwnd);
    TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.x, pt.y, 0, g_app.hwnd, nullptr);
    DestroyMenu(menu);
}

void onCommand(UINT id)
{
    switch (id) {
    case ID_OPEN:
        openApp();
        break;
    case ID_REAPPLY:
        if (applyProfile() == RL_OK)
            notify(L"Redline", L"Profile applied.");
        else
            notify(L"Redline", L"Could not apply the profile.", NIIF_ERROR);
        break;
    case ID_RESET:
        if (rl_tuning_reset(0) == RL_OK)
            notify(L"Redline", L"Tuning reset to stock settings.");
        break;
    case ID_AUTOSTART:
        setAutostart(!autostartEnabled());
        break;
    case ID_EXIT:
        DestroyWindow(g_app.hwnd);
        break;
    }
}

LRESULT CALLBACK wndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    if (msg == g_app.taskbarCreated && msg != 0) {
        addTrayIcon(); // Explorer restarted.
        return 0;
    }
    switch (msg) {
    case WM_TRAY:
        switch (LOWORD(lp)) {
        case WM_CONTEXTMENU:
        case WM_RBUTTONUP:
            showMenu();
            break;
        case NIN_SELECT:
        case NIN_KEYSELECT:
        case WM_LBUTTONDBLCLK:
            openApp();
            break;
        }
        return 0;
    case WM_COMMAND:
        onCommand(LOWORD(wp));
        return 0;
    case WM_TIMER:
        if (wp == kWatchTimer) {
            watchTick();
        } else if (wp == kStableTimer) {
            KillTimer(hwnd, kStableTimer);
            std::error_code ec;
            fs::remove(g_app.pendingPath, ec);
        }
        return 0;
    case WM_POWERBROADCAST:
        if (wp == PBT_APMRESUMEAUTOMATIC)
            watchTick(); // Sleep often drops custom tuning.
        return TRUE;
    case WM_DESTROY:
        KillTimer(hwnd, kWatchTimer);
        Shell_NotifyIconW(NIM_DELETE, &g_app.icon);
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

} // namespace

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR cmdLine, int)
{
    HANDLE mutex = CreateMutexW(nullptr, TRUE, kMutexName);
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        // Already running: a second launch just opens the app.
        if (!wcsstr(cmdLine, L"--startup"))
            ShellExecuteW(nullptr, L"open", (exeDir() / L"Redline.exe").c_str(), nullptr, nullptr, SW_SHOWNORMAL);
        return 0;
    }

    g_app.instance = instance;
    g_app.dataDir = appDataDir();
    g_app.profilePath = g_app.dataDir / L"profile.json";
    g_app.pendingPath = g_app.dataDir / L"apply.pending";
    g_app.taskbarCreated = RegisterWindowMessageW(L"TaskbarCreated");

    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = wndProc;
    wc.hInstance = instance;
    wc.lpszClassName = kWindowClass;
    RegisterClassExW(&wc);
    // A hidden top-level window rather than a message-only one: those do
    // not receive broadcasts such as TaskbarCreated or power events.
    g_app.hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, kWindowClass, L"Redline", WS_POPUP, 0, 0, 0, 0, nullptr,
                                 nullptr, instance, nullptr);
    if (!g_app.hwnd)
        return 1;
    addTrayIcon();

    const rl_status st = rl_init();
    g_app.coreReady = st == RL_OK;
    if (!g_app.coreReady) {
        notify(L"Redline", L"Could not talk to the AMD driver. Is the AMD display driver installed?", NIIF_ERROR);
    } else {
        startupApply();
        SetTimer(g_app.hwnd, kWatchTimer, kWatchIntervalMs, nullptr);
    }

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    if (g_app.coreReady)
        rl_shutdown();
    if (mutex)
        CloseHandle(mutex);
    return 0;
}
