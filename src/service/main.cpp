// redline-service: small tray process that keeps the user's tuning
// profile applied. It applies the profile at logon, watches for the GPU
// falling back to factory settings (driver timeout, sleep, driver update)
// and reapplies it, and launches the Redline app on demand.

#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>

#include <chrono>
#include <cstdarg>
#include <cstdlib>
#include <cwchar>
#include <cstdio>
#include <filesystem>
#include <string>

#include "frametime.h"
#include "game_notify.h"
#include "hotkey.h"
#include "overlay.h"
#include "redline/redline.h"
#include "resource.h"

namespace fs = std::filesystem;

namespace {

constexpr wchar_t kWindowClass[] = L"RedlineServiceWindow";
constexpr wchar_t kMutexName[] = L"Local\\RedlineService";
constexpr wchar_t kRunKey[] = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
constexpr wchar_t kRunValue[] = L"Redline";

constexpr UINT WM_TRAY = WM_APP + 1;
constexpr UINT WM_OVERLAY_HOTKEY = WM_APP + 2; // from the keyboard hook thread
constexpr UINT_PTR kWatchTimer = 1;
constexpr UINT_PTR kStableTimer = 2;
constexpr UINT_PTR kSettingsTimer = 3;
constexpr UINT_PTR kFanTimer = 4; // fan hysteresis, see rl_fan_control_tick
constexpr int kProbeHotkey = 1; // only to see whether another program has the combination
// Always Ctrl+Alt plus a key the user picks; Ctrl+Alt+F by default.
constexpr UINT kHotkeyMods = MOD_CONTROL | MOD_ALT;
constexpr UINT kDefaultHotkeyKey = 'F';
constexpr UINT kDefaultPanelKey = 'R'; // the quick panel, Ctrl+Alt+R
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
    ID_OVERLAY,
    ID_EXIT,
};

struct App {
    HINSTANCE instance = nullptr;
    HWND hwnd = nullptr;
    UINT taskbarCreated = 0;
    NOTIFYICONDATAW icon{};
    bool coreReady = false;
    ULONGLONG lastReapply = 0;
    // Reapplies in a row for the same profile file. If the GPU keeps
    // reading as factory right after reapplying, the profile matches
    // stock as far as the driver can tell, so stop retrying.
    int reapplyStreak = 0;
    fs::file_time_type streakProfileTime{};
    fs::path dataDir;
    fs::path profilePath;
    fs::path pendingPath;
    fs::path sessionPath;
    // Profile version we already told the user about after a driver reset,
    // so the notice is not repeated every few seconds.
    fs::file_time_type resetNoticeFor{};
    bool previousBootUnclean = false;
    // When the PC last woke up. The driver sometimes drops tuning a little
    // after the resume notice, so a reset found shortly after still counts
    // as caused by sleep.
    ULONGLONG resumedAt = 0;
};

App g_app;

// Tray strings. The service follows the app's language setting
// (settings.json) and otherwise the Windows display language.
enum Str {
    S_OPEN,
    S_APPLY,
    S_RESET,
    S_AUTOSTART,
    S_EXIT,
    S_CRASH_GUARD,
    S_REAPPLIED,
    S_APPLIED,
    S_APPLY_FAILED,
    S_RESET_DONE,
    S_NO_DRIVER,
    S_DRIVER_RESET,
    S_UNCLEAN,
    S_FSR_TITLE,
    S_FSR_UPSCALING,
    S_FSR_BOTH,
    S_FSR_OFF,
    S_OVERLAY_MENU,
    S_OV_FPS,
    S_OV_GPU_USAGE,
    S_OV_GPU_TEMP,
    S_OV_GPU_HOTSPOT,
    S_OV_GPU_POWER,
    S_OV_GPU_CLOCK,
    S_OV_VRAM,
    S_OV_CPU_USAGE,
    S_OV_RAM,
    S_OV_FAN,
    S_OV_FRAMETIME,
    S_OV_CPU_TEMP,
    S_OV_CPU_POWER,
    S_COUNT,
};

const wchar_t* const kEnglish[S_COUNT] = {
    L"Open Redline",
    L"Apply profile",
    L"Reset tuning to stock",
    L"Start with Windows",
    L"Exit",
    L"The previous session did not finish cleanly after applying your profile. Tuning was left at stock settings.",
    L"The driver reset your tuning. Your profile was applied again.",
    L"Profile applied.",
    L"Could not apply the profile.",
    L"Tuning reset to stock settings.",
    L"Could not talk to the AMD driver. Is the AMD display driver installed?",
    L"The driver went back to factory settings, most likely after a crash or timeout. Your profile was not applied again: if you were testing an overclock or undervolt, back it off and apply again.",
    L"Windows did not shut down normally last time, so your profile was not applied. If your tuning caused it, change it before applying again.",
    L"AMD FSR 4",
    L"Available in this game. Pick FSR 3.1 in the game's graphics options.",
    L"FSR 4 upscaling and ML frame generation are available in this game. Pick FSR 3.1 in the game's graphics options.",
    L"This game can use FSR 4. Turn on FSR 4 Upscaling in Redline \u203a Graphics.",
    L"Show or hide overlay",
    L"FPS",
    L"GPU",
    L"GPU temp",
    L"Hotspot",
    L"GPU power",
    L"GPU clock",
    L"VRAM",
    L"CPU",
    L"RAM",
    L"Fan",
    L"Frame time",
    L"CPU temp",
    L"CPU power",
};

const wchar_t* const kPortuguese[S_COUNT] = {
    L"Abrir o Redline",
    L"Aplicar perfil",
    L"Restaurar ajustes de fábrica",
    L"Iniciar com o Windows",
    L"Sair",
    L"A sessão anterior não terminou normalmente depois de aplicar seu perfil. Os ajustes ficaram no padrão de fábrica.",
    L"O driver desfez seus ajustes. O perfil foi aplicado de novo.",
    L"Perfil aplicado.",
    L"Não foi possível aplicar o perfil.",
    L"Ajustes restaurados para o padrão de fábrica.",
    L"Não foi possível falar com o driver da AMD. O driver de vídeo da AMD está instalado?",
    L"O driver voltou às configurações de fábrica, provavelmente depois de um travamento. Seu perfil não foi aplicado de novo: se estava testando overclock ou undervolt, alivie os valores antes de aplicar outra vez.",
    L"O Windows não foi desligado normalmente da última vez, então seu perfil não foi aplicado. Se foram os seus ajustes que causaram isso, mude-os antes de aplicar de novo.",
    L"AMD FSR 4",
    L"Disponível neste jogo. Escolha o FSR 3.1 nas opções gráficas do jogo.",
    L"Upscaling FSR 4 e geração de quadros por ML disponíveis neste jogo. Escolha o FSR 3.1 nas opções gráficas do jogo.",
    L"Este jogo pode usar o FSR 4. Ative o Upscaling FSR 4 em Redline \u203a Gráficos.",
    L"Mostrar ou ocultar overlay",
    L"FPS",
    L"GPU",
    L"Temp. GPU",
    L"Hotspot",
    L"Consumo GPU",
    L"Clock GPU",
    L"VRAM",
    L"CPU",
    L"RAM",
    L"Ventoinha",
    L"Frametime",
    L"Temp. CPU",
    L"Consumo CPU",
};

const wchar_t* const* g_strings = kEnglish;

void slog(int32_t level, const char* fmt, ...)
{
    char buf[512];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    rl_log_write(level, buf);
}

const wchar_t* tr(Str id)
{
    return g_strings[id];
}

// settings.json is tiny and written by the app; a full JSON parser is not
// worth linking here. Returns the raw value after "key": (a string without
// its quotes, or true/false).
std::string readSetting(const fs::path& settingsPath, const char* key, const std::string& fallback)
{
    std::string text;
    if (FILE* f = _wfopen(settingsPath.c_str(), L"rb")) {
        char buf[1024];
        size_t n;
        while ((n = fread(buf, 1, sizeof(buf), f)) > 0)
            text.append(buf, n);
        fclose(f);
    }
    const size_t at = text.find("\"" + std::string(key) + "\"");
    if (at == std::string::npos)
        return fallback;
    size_t start = text.find(':', at);
    if (start == std::string::npos)
        return fallback;
    start = text.find_first_not_of(" \t\r\n", start + 1);
    if (start == std::string::npos)
        return fallback;
    if (text[start] == '"') {
        const size_t end = text.find('"', start + 1);
        return end == std::string::npos ? fallback : text.substr(start + 1, end - start - 1);
    }
    const size_t end = text.find_first_of(",}\r\n", start);
    std::string value = text.substr(start, end - start);
    while (!value.empty() && value.back() == ' ')
        value.pop_back();
    return value;
}

void loadLanguage(const fs::path& settingsPath)
{
    const std::string setting = readSetting(settingsPath, "language", "system");
    bool portuguese = setting == "pt-BR";
    if (setting == "system")
        portuguese = PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_PORTUGUESE;
    g_strings = portuguese ? kPortuguese : kEnglish;
}

// The overlay follows settings.json, checked once a second, so changes in
// the app show up right away.
fs::file_time_type g_settingsTime{};
UINT g_hotkeyMods = 0, g_hotkeyKey = 0;
UINT g_panelKey = 0;
bool g_hotkeyOk = false;

// "Ctrl+Alt+F", with key names from the keyboard layout.
std::wstring hotkeyName(UINT mods, UINT key)
{
    std::wstring name;
    if (mods & MOD_CONTROL)
        name += L"Ctrl+";
    if (mods & MOD_ALT)
        name += L"Alt+";
    if (mods & MOD_SHIFT)
        name += L"Shift+";
    if (mods & MOD_WIN)
        name += L"Win+";
    wchar_t keyName[64] = {};
    const LONG scan = static_cast<LONG>(MapVirtualKeyW(key, MAPVK_VK_TO_VSC)) << 16;
    if (key >= VK_F1 && key <= VK_F24)
        swprintf(keyName, 64, L"F%u", key - VK_F1 + 1);
    else if (scan == 0 || GetKeyNameTextW(scan, keyName, 64) == 0)
        swprintf(keyName, 64, L"0x%02X", key);
    return name + keyName;
}

// Sets the overlay shortcut from settings. The keyboard hook does the
// listening (hotkey.h says why); registering the combination for a moment
// only tells whether another program already uses it, which goes to
// overlay.status for the app to show.
void applyHotkey(UINT mods, UINT key)
{
    if (mods == g_hotkeyMods && key == g_hotkeyKey && g_hotkeyOk)
        return;
    g_hotkeyMods = mods;
    g_hotkeyKey = key;
    redline::hotkeySetKey(redline::kHotkeyOverlay, key);
    g_hotkeyOk = RegisterHotKey(g_app.hwnd, kProbeHotkey, mods | MOD_NOREPEAT, key) != FALSE;
    if (g_hotkeyOk)
        UnregisterHotKey(g_app.hwnd, kProbeHotkey);
    else
        slog(RL_LOG_WARN, "overlay hotkey mods=%u key=0x%02X is also used by another program", mods, key);
    if (FILE* f = _wfopen((g_app.dataDir / L"overlay.status").c_str(), L"wb")) {
        fprintf(f, "{ \"hotkey_mods\": %u, \"hotkey_key\": %u, \"hotkey_ok\": %s }\n", mods, key,
                g_hotkeyOk ? "true" : "false");
        fclose(f);
    }
}

void loadOverlayConfig(bool force = false)
{
    const fs::path path = g_app.dataDir / L"settings.json";
    std::error_code ec;
    const auto time = fs::last_write_time(path, ec);
    if (!force && (ec || time == g_settingsTime))
        return;
    g_settingsTime = ec ? fs::file_time_type{} : time;

    redline::OverlayConfig config;
    // "off", "games" or "always". Builds before the mode existed only had
    // the on/off switch, which now means "games".
    const std::string mode = readSetting(path, "overlay_mode", "");
    if (mode == "always")
        config.mode = redline::OverlayMode::Always;
    else if (mode == "games" || (mode.empty() && readSetting(path, "overlay_enabled", "false") == "true"))
        config.mode = redline::OverlayMode::Games;
    else
        config.mode = redline::OverlayMode::Off;
    const std::string corner = readSetting(path, "overlay_position", "top_left");
    config.corner = corner == "top_center"     ? redline::OverlayCorner::TopCenter
                    : corner == "top_right"    ? redline::OverlayCorner::TopRight
                    : corner == "bottom_left"  ? redline::OverlayCorner::BottomLeft
                    : corner == "bottom_right" ? redline::OverlayCorner::BottomRight
                                               : redline::OverlayCorner::TopLeft;
    config.horizontal = readSetting(path, "overlay_layout", "vertical") == "horizontal";
    // overlaySetConfig keeps both in range.
    config.scalePct = std::atoi(readSetting(path, "overlay_scale", "100").c_str());
    config.opacityPct = std::atoi(readSetting(path, "overlay_opacity", "85").c_str());
    // Missing means "never chosen" (keep the defaults); an empty list is a
    // real choice of nothing.
    const std::string metrics = readSetting(path, "overlay_metrics", "\x01");
    if (metrics != "\x01")
        config.metrics = redline::overlayParseMetrics(metrics.c_str());
    redline::overlaySetConfig(config);

    // Always Ctrl+Alt with a letter, a digit or F1-F12; anything else in
    // the file falls back to the default.
    const UINT mods = static_cast<UINT>(std::atoi(readSetting(path, "overlay_hotkey_mods", "0").c_str()));
    UINT key = static_cast<UINT>(std::atoi(readSetting(path, "overlay_hotkey_key", "0").c_str()));
    const bool allowed = (key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9') || (key >= VK_F1 && key <= VK_F12);
    if (mods != kHotkeyMods || !allowed)
        key = kDefaultHotkeyKey;
    applyHotkey(kHotkeyMods, key);

    // The quick panel: Ctrl+Alt+R unless settings pick another key the same
    // way; none while the overlay already uses that key.
    UINT panelKey = static_cast<UINT>(std::atoi(readSetting(path, "panel_hotkey_key", "0").c_str()));
    const bool panelAllowed = (panelKey >= 'A' && panelKey <= 'Z') || (panelKey >= '0' && panelKey <= '9') ||
                              (panelKey >= VK_F1 && panelKey <= VK_F12);
    if (!panelAllowed)
        panelKey = kDefaultPanelKey;
    if (panelKey == key)
        panelKey = 0;
    if (panelKey != g_panelKey) {
        g_panelKey = panelKey;
        redline::hotkeySetKey(redline::kHotkeyPanel, panelKey);
        if (panelKey == 0)
            slog(RL_LOG_WARN, "quick panel hotkey off: the overlay uses the same key");
    }
}

// Read on every game launch, so turning it off in the app takes effect
// without restarting the service.
bool gameNotificationsEnabled()
{
    return readSetting(g_app.dataDir / L"settings.json", "game_notifications", "true") != "false";
}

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

// Something that tells this boot apart from the previous one, to know
// whether a marker file was left by an earlier boot or by this one (the
// service restarted, e.g. by the installer). Windows counts boots in
// BootId. The fallback, boot time from the clock, can drift by hours when
// the clock is fixed after startup (common when dual booting Linux, which
// keeps the hardware clock in UTC), so it only counts a large gap.
std::string bootIdentity()
{
    DWORD bootId = 0;
    DWORD size = sizeof(bootId);
    if (RegGetValueW(HKEY_LOCAL_MACHINE,
                     L"SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Memory Management\\PrefetchParameters",
                     L"BootId", RRF_RT_REG_DWORD, nullptr, &bootId, &size) == ERROR_SUCCESS)
        return "boot " + std::to_string(bootId);
    using namespace std::chrono;
    const auto now = duration_cast<seconds>(system_clock::now().time_since_epoch()).count();
    return "time " + std::to_string(now - static_cast<long long>(GetTickCount64() / 1000));
}

bool sameBoot(const std::string& a, const std::string& b)
{
    if (a.rfind("time ", 0) == 0 && b.rfind("time ", 0) == 0) {
        // Same boot unless the boot times are further apart than any clock
        // correction (a day), or the uptime would not fit.
        const long long ta = std::atoll(a.c_str() + 5), tb = std::atoll(b.c_str() + 5);
        return std::llabs(ta - tb) < 24 * 3600;
    }
    return a == b;
}

// A marker that lives while the service runs and is removed when it exits
// normally or Windows shuts down. Finding one from an earlier boot means
// that boot ended in a hard reset, a blue screen or a power cut.
bool previousBootUnclean()
{
    const std::string current = bootIdentity();
    bool unclean = false;
    if (FILE* f = _wfopen(g_app.sessionPath.c_str(), L"rb")) {
        char buf[64] = {};
        if (fgets(buf, sizeof(buf), f)) {
            std::string stored(buf);
            while (!stored.empty() && (stored.back() == '\n' || stored.back() == '\r'))
                stored.pop_back();
            unclean = !stored.empty() && !sameBoot(stored, current);
        }
        fclose(f);
    }
    std::error_code ec;
    fs::create_directories(g_app.dataDir, ec);
    if (FILE* f = _wfopen(g_app.sessionPath.c_str(), L"wb")) {
        fprintf(f, "%s\n", current.c_str());
        fclose(f);
    }
    return unclean;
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
        slog(RL_LOG_WARN, "crash guard: previous session did not finish after applying, leaving GPU at stock");
        notify(L"Redline", tr(S_CRASH_GUARD), NIIF_WARNING);
        return;
    }

    int32_t enabled = 0;
    if (!hasProfile() || rl_profile_apply_on_startup(g_app.profilePath.c_str(), &enabled) != RL_OK || !enabled) {
        slog(RL_LOG_INFO, "startup: nothing to apply (profile %s, apply on startup %d)",
             hasProfile() ? "present" : "missing", enabled);
        return;
    }
    if (g_app.previousBootUnclean) {
        slog(RL_LOG_WARN, "previous boot did not shut down cleanly, leaving GPU at stock");
        notify(L"Redline", tr(S_UNCLEAN), NIIF_WARNING);
        return;
    }
    slog(RL_LOG_INFO, "startup: applying profile");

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

// Called every few seconds and after resume. Sleep and hibernation drop
// custom tuning on their own, so after a resume the profile is put back.
// Any other time the GPU is found at factory settings, the usual cause is
// a driver timeout or crash, which is often the tuning itself (a too low
// undervolt); putting it back would just crash again, so tell the user
// instead, the way AMD Software does.
void watchTick(bool afterResume = false)
{
    if (!g_app.coreReady || !hasProfile())
        return;
    constexpr ULONGLONG kResumeGraceMs = 120000;
    if (g_app.resumedAt != 0 && GetTickCount64() - g_app.resumedAt < kResumeGraceMs)
        afterResume = true;
    if (GetTickCount64() - g_app.lastReapply < kReapplyCooldownMs)
        return;
    std::error_code ec;
    const auto profileTime = fs::last_write_time(g_app.profilePath, ec);
    // The app just wrote the profile and is applying it (which starts
    // with a factory reset): leave it alone instead of racing it.
    if (!ec && fs::file_time_type::clock::now() - profileTime < std::chrono::seconds(10))
        return;
    if (profileTime != g_app.streakProfileTime) {
        g_app.streakProfileTime = profileTime;
        g_app.reapplyStreak = 0;
    }
    if (g_app.reapplyStreak >= 3)
        return;
    int32_t needed = 0;
    if (rl_profile_needs_reapply(g_app.profilePath.c_str(), &needed) != RL_OK || !needed) {
        g_app.reapplyStreak = 0;
        return;
    }
    if (!afterResume) {
        if (g_app.resetNoticeFor != profileTime) {
            g_app.resetNoticeFor = profileTime;
            slog(RL_LOG_WARN, "GPU is back at factory settings outside a resume, likely a driver reset: not reapplying");
            notify(L"Redline", tr(S_DRIVER_RESET), NIIF_WARNING);
        }
        return;
    }
    ++g_app.reapplyStreak;
    g_app.lastReapply = GetTickCount64();
    slog(RL_LOG_WARN, "GPU is back at factory settings, reapplying profile (try %d of 3)", g_app.reapplyStreak);
    if (applyProfile() == RL_OK)
        notify(L"Redline", tr(S_REAPPLIED));
}

// The quick panel is the app started with --panel. Once it runs it stays
// in the background, hidden, and a named event shows or hides it, so it
// opens at once from the second time on (see PanelWindow.xaml.cs).
void togglePanel()
{
    // Only over a game: not on the desktop or the Start menu.
    if (!redline::overlayPanelAllowed()) {
        slog(RL_LOG_INFO, "panel shortcut ignored: no game in front");
        return;
    }
    // The panel has to come in front of the game, which Windows only lets
    // a program do when the one in front allows it.
    AllowSetForegroundWindow(ASFW_ANY);
    if (HANDLE ev = OpenEventW(EVENT_MODIFY_STATE, FALSE, L"Local\\RedlinePanelToggle")) {
        SetEvent(ev);
        CloseHandle(ev);
        return;
    }
    const fs::path exe = exeDir() / L"Redline.exe";
    ShellExecuteW(nullptr, L"open", exe.c_str(), L"--panel", exeDir().c_str(), SW_SHOWNORMAL);
}

void openApp()
{
    const fs::path exe = exeDir() / L"Redline.exe";
    ShellExecuteW(nullptr, L"open", exe.c_str(), nullptr, exeDir().c_str(), SW_SHOWNORMAL);
}

void showMenu()
{
    HMENU menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING, ID_OPEN, tr(S_OPEN));
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    const UINT tuningFlags = (g_app.coreReady && hasProfile()) ? MF_STRING : MF_STRING | MF_GRAYED;
    AppendMenuW(menu, tuningFlags, ID_REAPPLY, tr(S_APPLY));
    AppendMenuW(menu, g_app.coreReady ? MF_STRING : MF_STRING | MF_GRAYED, ID_RESET, tr(S_RESET));
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    std::wstring overlayItem = tr(S_OVERLAY_MENU);
    if (g_hotkeyKey != 0)
        overlayItem += L"\t" + hotkeyName(g_hotkeyMods, g_hotkeyKey);
    AppendMenuW(menu, g_app.coreReady ? MF_STRING : MF_STRING | MF_GRAYED, ID_OVERLAY, overlayItem.c_str());
    AppendMenuW(menu, MF_STRING | (autostartEnabled() ? MF_CHECKED : 0), ID_AUTOSTART, tr(S_AUTOSTART));
    AppendMenuW(menu, MF_STRING, ID_EXIT, tr(S_EXIT));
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
        slog(RL_LOG_INFO, "tray: apply profile");
        if (applyProfile() == RL_OK)
            notify(L"Redline", tr(S_APPLIED));
        else
            notify(L"Redline", tr(S_APPLY_FAILED), NIIF_ERROR);
        break;
    case ID_RESET: {
        // Same as the app's reset: drop the profile too, or the watch
        // timer would put it back a few seconds later.
        std::error_code ec;
        fs::remove(g_app.profilePath, ec);
        slog(RL_LOG_INFO, "tray: reset to stock, profile removed");
        // Same as AMD Software: back to the Default preset, not just factory
        // values in manual mode (which the app would show as Custom).
        if (rl_tuning_reset(0) == RL_OK) {
            rl_preset_set(0, RL_PRESET_BALANCED);
            notify(L"Redline", tr(S_RESET_DONE));
        }
        break;
    }
    case ID_OVERLAY:
        redline::overlayToggle();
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
        } else if (wp == kSettingsTimer) {
            loadOverlayConfig();
        } else if (wp == kFanTimer) {
            int32_t active = 0;
            rl_fan_control_tick(g_app.profilePath.c_str(), &active);
        } else if (wp == kStableTimer) {
            KillTimer(hwnd, kStableTimer);
            std::error_code ec;
            fs::remove(g_app.pendingPath, ec);
        }
        return 0;
    case WM_OVERLAY_HOTKEY:
        if (wp == redline::kHotkeyPanel)
            togglePanel();
        else
            redline::overlayToggle();
        return 0;
    case WM_ENDSESSION:
        // A normal logoff or shutdown is not a crash: clear the guard so the
        // profile is applied again at the next logon.
        if (wp) {
            if (g_app.coreReady)
                rl_fan_control_stop();
            std::error_code ec;
            fs::remove(g_app.pendingPath, ec);
            fs::remove(g_app.sessionPath, ec);
            slog(RL_LOG_INFO, "session ending");
        }
        return 0;
    case WM_POWERBROADCAST:
        if (wp == PBT_APMRESUMEAUTOMATIC) {
            slog(RL_LOG_INFO, "resumed from sleep");
            g_app.resumedAt = GetTickCount64();
            watchTick(true); // Sleep often drops custom tuning.
        }
        return TRUE;
    case WM_DESTROY: {
        // Exiting from the tray is a clean end too; without this the next
        // boot would read the leftover marker as a crash.
        std::error_code ec;
        fs::remove(g_app.sessionPath, ec);
        KillTimer(hwnd, kWatchTimer);
        KillTimer(hwnd, kSettingsTimer);
        KillTimer(hwnd, kFanTimer);
        redline::hotkeyStop();
        Shell_NotifyIconW(NIM_DELETE, &g_app.icon);
        PostQuitMessage(0);
        return 0;
    }
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

} // namespace

// --stress <seconds>: runs the driver's stress test in this process and
// exits. AMD's test cannot be stopped once started, but it stops with the
// process that started it, so the app runs it here and ends this process
// when the user presses Stop. The outcome goes to stress.result for the
// app ("passed", "failed" or "error"), with this process id so a stale
// file is never mistaken for the current test.
int runStressTest(int seconds)
{
    const fs::path dataDir = appDataDir();
    std::error_code ec;
    fs::create_directories(dataDir, ec);
    rl_log_open((dataDir / L"logs" / L"service.log").c_str(), "stress");
    auto finish = [&](const char* outcome, int code) {
        if (FILE* f = _wfopen((dataDir / L"stress.result").c_str(), L"wb")) {
            fprintf(f, "%lu %s\n", GetCurrentProcessId(), outcome);
            fclose(f);
        }
        rl_log_write(code == 0 ? RL_LOG_INFO : RL_LOG_WARN, outcome);
        return code;
    };
    if (seconds <= 0 || seconds > 3600)
        return finish("error", 2);
    if (rl_init() != RL_OK)
        return finish("error", 3);

    // No input for minutes turns the screen off, which looks like a crash.
    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
    int code = 0;
    const char* outcome = "error";
    // Ask first, as the app always did before starting: the driver turned
    // down a start that came with no support check. It can also answer
    // "busy" or "not supported" for a moment right after initialization,
    // so a failed start is tried again for a few seconds.
    int32_t supported = 0;
    rl_status st = rl_stress_supported(0, &supported);
    if (st != RL_OK || !supported) {
        char buf[96];
        snprintf(buf, sizeof(buf), "stress test not supported (%s, supported=%d)", rl_status_name(st), supported);
        rl_log_write(RL_LOG_WARN, buf);
    }
    for (int attempt = 0; attempt < 10; ++attempt) {
        st = rl_stress_start(0, seconds);
        if (st == RL_OK)
            break;
        Sleep(500);
    }
    if (st != RL_OK) {
        code = 4;
    } else {
        // The driver needs a little longer than the requested length to wrap
        // up; give up only well past it.
        const ULONGLONG deadline = GetTickCount64() + (static_cast<ULONGLONG>(seconds) + 180) * 1000;
        rl_stress_state state = RL_STRESS_RUNNING;
        while (rl_stress_state_get(&state) == RL_OK && state == RL_STRESS_RUNNING && GetTickCount64() < deadline)
            Sleep(500);
        if (state == RL_STRESS_PASSED) {
            outcome = "passed";
        } else if (state == RL_STRESS_FAILED) {
            outcome = "failed";
            code = 1;
        } else {
            code = 5;
        }
    }
    SetThreadExecutionState(ES_CONTINUOUS);
    rl_shutdown();
    return finish(outcome, code);
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR cmdLine, int)
{
    // Before the single-instance check: the stress helper runs next to the
    // tray service, not instead of it.
    if (const wchar_t* arg = wcsstr(cmdLine, L"--stress "))
        return runStressTest(_wtoi(arg + 9));
    // --monitor: the frame time helper, started elevated at logon by the
    // scheduled task the app creates (frametime.h). --stop-monitor asks it
    // to stop, for the installer.
    if (wcsstr(cmdLine, L"--stop-monitor")) {
        redline::frametimeStopMonitor();
        return 0;
    }
    if (wcsstr(cmdLine, L"--monitor"))
        return redline::runFrametimeMonitor(appDataDir() / L"logs" / L"service.log");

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
    g_app.sessionPath = g_app.dataDir / L"session.running";
    loadLanguage(g_app.dataDir / L"settings.json");
    rl_log_open((g_app.dataDir / L"logs" / L"service.log").c_str(), "service");
    slog(RL_LOG_INFO, "service started%s", wcsstr(cmdLine, L"--startup") ? " (--startup)" : "");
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
        notify(L"Redline", tr(S_NO_DRIVER), NIIF_ERROR);
    } else {
        g_app.previousBootUnclean = previousBootUnclean();
        startupApply();
        SetTimer(g_app.hwnd, kWatchTimer, kWatchIntervalMs, nullptr);
        redline::gameNotifySetText({tr(S_FSR_TITLE), tr(S_FSR_UPSCALING), tr(S_FSR_BOTH), tr(S_FSR_OFF)});
        redline::gameNotifyStart(instance, gameNotificationsEnabled);

        redline::OverlayText overlayText{};
        for (int i = 0; i < redline::kOverlayMetricCount; ++i)
            overlayText.labels[i] = tr(static_cast<Str>(S_OV_FPS + i));
        overlayText.decimalComma = g_strings == kPortuguese;
        redline::overlayStart(instance, overlayText);
        redline::hotkeyStart(g_app.hwnd, WM_OVERLAY_HOTKEY);
        loadOverlayConfig(true);
        SetTimer(g_app.hwnd, kSettingsTimer, 1000, nullptr);
        SetTimer(g_app.hwnd, kFanTimer, 1000, nullptr);
    }

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    redline::overlayStop();
    redline::gameNotifyStop();
    slog(RL_LOG_INFO, "service exiting");
    if (g_app.coreReady) {
        rl_fan_control_stop();
        rl_shutdown();
    }
    if (mutex)
        CloseHandle(mutex);
    return 0;
}
