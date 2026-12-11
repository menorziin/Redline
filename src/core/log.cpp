// Plain-text log, one file per process (app or service). Kept small: the
// file is rotated to <name>.1 when it grows past 1 MB at open time.

#include "log.h"

#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <filesystem>
#include <mutex>
#include <share.h>
#include <string>

namespace {

std::mutex g_mutex;
FILE* g_file = nullptr;
std::string g_component = "redline";

constexpr uintmax_t kMaxSize = 1024 * 1024;

const char* levelName(int32_t level)
{
    switch (level) {
    case RL_LOG_WARN: return "WARN ";
    case RL_LOG_ERROR: return "ERROR";
    default: return "INFO ";
    }
}

void writeLine(int32_t level, const char* text)
{
    std::lock_guard lock(g_mutex);
    if (!g_file)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    std::fprintf(g_file, "%04u-%02u-%02u %02u:%02u:%02u.%03u [%s] %s %s\n", t.wYear, t.wMonth, t.wDay, t.wHour,
                 t.wMinute, t.wSecond, t.wMilliseconds, g_component.c_str(), levelName(level), text);
    std::fflush(g_file);
}

void vlog(int32_t level, const char* fmt, va_list args)
{
    char buf[1024];
    std::vsnprintf(buf, sizeof(buf), fmt, args);
    writeLine(level, buf);
}

} // namespace

namespace redline {

void log(int32_t level, const char* fmt, ...)
{
    va_list args;
    va_start(args, fmt);
    vlog(level, fmt, args);
    va_end(args);
}

rl_status logged(rl_status st, const char* fmt, ...)
{
    char buf[768];
    va_list args;
    va_start(args, fmt);
    std::vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    if (st == RL_OK)
        log(RL_LOG_INFO, "%s: ok", buf);
    else
        log(RL_LOG_ERROR, "%s: %s", buf, rl_status_name(st));
    return st;
}

} // namespace redline

extern "C" {

RL_API rl_status rl_log_open(const wchar_t* path, const char* component)
{
    if (!path)
        return RL_E_INVALID_ARG;
    namespace fs = std::filesystem;
    std::error_code ec;
    fs::path p(path);
    fs::create_directories(p.parent_path(), ec);
    if (fs::exists(p, ec) && fs::file_size(p, ec) > kMaxSize) {
        fs::path old = p;
        old += L".1";
        fs::rename(p, old, ec);
    }

    {
        std::lock_guard lock(g_mutex);
        if (g_file)
            std::fclose(g_file);
        // Shared so the log can be opened while the process is running.
        g_file = _wfsopen(p.c_str(), L"a", _SH_DENYNO);
        if (component && *component)
            g_component = component;
    }
    if (!g_file)
        return RL_E_IO;
    redline::log(RL_LOG_INFO, "---- log opened (pid %lu) ----", GetCurrentProcessId());
    return RL_OK;
}

RL_API void rl_log_write(int32_t level, const char* message)
{
    if (message)
        writeLine(level, message);
}

} // extern "C"
