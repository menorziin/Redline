#include "frametime.h"

#include "cputemp.h"

#include <evntcons.h>
#include <evntrace.h>
#include <sddl.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <initializer_list>
#include <iterator>
#include <thread>

#include "redline/redline.h"

// Windows 8 and later; the SDK only declares it when building for them.
#ifndef EVENT_TRACE_USE_MS_FLUSH_TIMER
#define EVENT_TRACE_USE_MS_FLUSH_TIMER 0x00000010
#endif

namespace fs = std::filesystem;

namespace redline {
namespace {

// Shared between the helper (writer) and the tray service (reader). Both
// run in the user's session, so the Local namespace is enough.
constexpr wchar_t kMapName[] = L"Local\\RedlineFrametime";
constexpr wchar_t kStopName[] = L"Local\\RedlineFrametimeStop";
constexpr wchar_t kMutexName[] = L"Local\\RedlineFrametimeMonitor";
constexpr wchar_t kSessionName[] = L"Redline Frametime";

constexpr uint32_t kMagic = 0x54464C52; // "RLFT"
constexpr uint32_t kVersion = 3; // 2: CPU temperature, 3: CPU power
constexpr uint32_t kRing = 1024;

struct Shared {
    uint32_t magic;
    uint32_t version;
    volatile ULONGLONG heartbeat; // GetTickCount64 of the helper, every 250 ms
    volatile ULONGLONG lastFrame; // GetTickCount64 at the latest frame
    volatile LONG pid;            // process the frames belong to
    volatile LONG count;          // frames written since pid was set
    float ms[kRing];              // ring of frame times, at count % kRing
    volatile ULONGLONG cpuTempTick; // GetTickCount64 at the latest reading
    volatile LONG cpuTemp;          // CPU temperature in hundredths of °C (cputemp.h)
    volatile LONG cpuPower;         // CPU package power in tenths of W
    volatile ULONGLONG cpuPowerTick; // GetTickCount64 at the latest power reading
};

// The event providers and the "a frame is being presented" events, as
// PresentMon (MIT, GameTechDev/PresentMon) lists them.
constexpr GUID kDxgi = {0xCA11C036, 0x0102, 0x4A2D, {0xA6, 0xAD, 0xF0, 0x3C, 0xFE, 0xD5, 0xD3, 0xC9}};
constexpr GUID kD3D9 = {0x783ACA0A, 0x790E, 0x4D7F, {0x84, 0x51, 0xAA, 0x85, 0x05, 0x11, 0xC6, 0xB9}};
constexpr USHORT kDxgiPresentStart = 0x2A;
constexpr USHORT kD3D9PresentStart = 0x01;
constexpr ULONGLONG kPresentKeywords = 0x8000000000000002ull; // analytic channel + "events"

// Vulkan and OpenGL don't go through DXGI or D3D9: their frames are seen
// only in the graphics kernel, whose events fire for every API. Present_Info
// ends a kernel present and the PresentHistory events hand a frame to the
// display; PresentMon reads the same ones for games outside DirectX. The
// Performance keyword is left out, as PresentMon does, for its side effects.
constexpr GUID kDxgKrnl = {0x802EC45A, 0x1E99, 0x4B83, {0x99, 0x20, 0x87, 0xC9, 0x82, 0x77, 0xBA, 0x9D}};
constexpr USHORT kKrnlPresentInfo = 0x00B8;
constexpr USHORT kKrnlPresentHistory = 0x00AB;
constexpr USHORT kKrnlPresentHistoryDetailed = 0x00D7;
constexpr ULONGLONG kKrnlKeywords = 0x0000000008000001ull; // Base + Present (Windows 11)

// A game whose DirectX frames were seen this recently is measured by them
// alone, so its kernel events don't count each frame twice.
constexpr double kDirectXHoldMs = 2000;
// The kernel events of one frame come within microseconds of each other;
// nothing runs at 1000 FPS, so closer than this is the same frame.
constexpr double kSameFrameMs = 1.0;

// --- Helper -------------------------------------------------------------

Shared* g_shared = nullptr;
std::atomic<DWORD> g_target{0}; // the process in front
double g_qpcPerMs = 0;
DWORD g_lastPid = 0;
LONGLONG g_lastStamp = 0;
bool g_lastKernel = false;    // the latest frame came from the kernel events
LONGLONG g_directXStamp = 0;  // the latest DirectX frame of the game in front

void mlog(int32_t level, const char* fmt, unsigned long a = 0)
{
    char buf[256];
    snprintf(buf, sizeof(buf), fmt, a);
    rl_log_write(level, buf);
}

// Whether a process is Redline itself (the app or the quick panel).
bool isRedline(DWORD pid)
{
    if (pid == 0)
        return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process)
        return false;
    wchar_t buf[MAX_PATH * 2] = {};
    DWORD size = static_cast<DWORD>(std::size(buf));
    bool redline = false;
    if (QueryFullProcessImageNameW(process, 0, buf, &size))
        redline = _wcsicmp(std::filesystem::path(buf).filename().c_str(), L"Redline.exe") == 0;
    CloseHandle(process);
    return redline;
}

// Called on the trace thread for every event the session lets through.
void WINAPI onEvent(PEVENT_RECORD record)
{
    const EVENT_HEADER& h = record->EventHeader;
    const USHORT id = h.EventDescriptor.Id;
    const bool directX = (IsEqualGUID(h.ProviderId, kDxgi) && id == kDxgiPresentStart) ||
                         (IsEqualGUID(h.ProviderId, kD3D9) && id == kD3D9PresentStart);
    const bool kernel = !directX && IsEqualGUID(h.ProviderId, kDxgKrnl) &&
                        (id == kKrnlPresentInfo || id == kKrnlPresentHistory || id == kKrnlPresentHistoryDetailed);
    const DWORD target = g_target.load(std::memory_order_relaxed);
    if ((!directX && !kernel) || target == 0 || h.ProcessId != target)
        return;
    const LONGLONG stamp = h.TimeStamp.QuadPart; // QPC ticks (ClientContext 1)
    if (g_lastPid != target) {
        // A new game in front: start its frames over.
        g_lastPid = target;
        g_lastStamp = stamp;
        g_lastKernel = kernel;
        g_directXStamp = directX ? stamp : 0;
        g_shared->count = 0;
        g_shared->pid = static_cast<LONG>(target);
        return;
    }
    if (directX) {
        g_directXStamp = stamp;
    } else {
        if (g_directXStamp != 0 && (stamp - g_directXStamp) / g_qpcPerMs < kDirectXHoldMs)
            return; // a DirectX game: its own events measure it
        if (g_lastKernel && (stamp - g_lastStamp) / g_qpcPerMs < kSameFrameMs)
            return; // another event of the frame just counted
    }
    if (kernel != g_lastKernel) {
        // Switched between the two kinds of events: the gap isn't a frame.
        g_lastKernel = kernel;
        g_lastStamp = stamp;
        return;
    }
    const double ms = (stamp - g_lastStamp) / g_qpcPerMs;
    g_lastStamp = stamp;
    if (ms <= 0 || ms > 1000) // paused, loading or alt-tabbed: not a frame time
        return;
    const LONG n = g_shared->count;
    g_shared->ms[static_cast<uint32_t>(n) % kRing] = static_cast<float>(ms);
    MemoryBarrier(); // the value before the count that publishes it
    g_shared->count = n + 1;
    g_shared->lastFrame = GetTickCount64();
}

// The session's properties block, with room for its name after it.
struct Properties {
    EVENT_TRACE_PROPERTIES props;
    wchar_t name[64];
};

Properties makeProperties()
{
    Properties p{};
    p.props.Wnode.BufferSize = sizeof(Properties);
    p.props.Wnode.Flags = WNODE_FLAG_TRACED_GUID;
    p.props.Wnode.ClientContext = 1; // timestamps in QPC ticks
    p.props.LoggerNameOffset = offsetof(Properties, name);
    // Small buffers flushed every 100 ms, so the overlay's graph keeps up:
    // with the default 64 KB a buffer holds seconds of frames.
    p.props.LogFileMode = EVENT_TRACE_REAL_TIME_MODE | EVENT_TRACE_USE_MS_FLUSH_TIMER;
    p.props.FlushTimer = 100;
    p.props.BufferSize = 4; // KB
    p.props.MinimumBuffers = 4;
    p.props.MaximumBuffers = 32;
    return p;
}

void stopSession()
{
    Properties p = makeProperties();
    ControlTraceW(0, kSessionName, &p.props, EVENT_TRACE_CONTROL_STOP);
}

// Turns on one provider, only for the given events when Windows allows
// filtering by event (8.1 and later). Without the filter a chatty provider
// (the graphics kernel) is better left off: allUnfiltered says whether to
// fall back to all of its events.
ULONG enableProvider(TRACEHANDLE session, const GUID& provider, std::initializer_list<USHORT> ids,
                     ULONGLONG keywords, bool allUnfiltered)
{
    alignas(EVENT_FILTER_EVENT_ID) unsigned char buf[sizeof(EVENT_FILTER_EVENT_ID) + 8 * sizeof(USHORT)]{};
    auto* filter = reinterpret_cast<EVENT_FILTER_EVENT_ID*>(buf);
    filter->FilterIn = TRUE;
    filter->Count = 0;
    for (USHORT id : ids)
        filter->Events[filter->Count++] = id;
    EVENT_FILTER_DESCRIPTOR desc{};
    desc.Ptr = reinterpret_cast<ULONGLONG>(filter);
    desc.Size = static_cast<ULONG>(offsetof(EVENT_FILTER_EVENT_ID, Events) + filter->Count * sizeof(USHORT));
    desc.Type = EVENT_FILTER_TYPE_EVENT_ID;
    ENABLE_TRACE_PARAMETERS params{};
    params.Version = ENABLE_TRACE_PARAMETERS_VERSION_2;
    params.EnableFilterDesc = &desc;
    params.FilterDescCount = 1;
    ULONG st = EnableTraceEx2(session, &provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, TRACE_LEVEL_INFORMATION,
                              keywords, 0, 0, &params);
    if (st != ERROR_SUCCESS && allUnfiltered)
        st = EnableTraceEx2(session, &provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, TRACE_LEVEL_INFORMATION,
                            keywords, 0, 0, nullptr);
    return st;
}

// Read by everyone in the session, written only by the helper (and
// SYSTEM and administrators). The tray service runs without elevation.
bool securityFor(const wchar_t* sddl, SECURITY_ATTRIBUTES& sa)
{
    sa = {sizeof(sa), nullptr, FALSE};
    return ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, &sa.lpSecurityDescriptor,
                                                                nullptr) != FALSE;
}

// --- Reader -------------------------------------------------------------

HANDLE g_readMap = nullptr;
const Shared* g_view = nullptr;
ULONGLONG g_nextOpen = 0;

bool openView()
{
    if (g_view)
        return true;
    const ULONGLONG now = GetTickCount64();
    if (now < g_nextOpen)
        return false;
    g_nextOpen = now + 3000; // the helper isn't there: don't ask every tick
    g_readMap = OpenFileMappingW(FILE_MAP_READ, FALSE, kMapName);
    if (!g_readMap)
        return false;
    g_view = static_cast<const Shared*>(MapViewOfFile(g_readMap, FILE_MAP_READ, 0, 0, sizeof(Shared)));
    if (!g_view) {
        CloseHandle(g_readMap);
        g_readMap = nullptr;
        return false;
    }
    return true;
}

} // namespace

int runFrametimeMonitor(const std::filesystem::path& log)
{
    HANDLE mutex = CreateMutexW(nullptr, TRUE, kMutexName);
    if (GetLastError() == ERROR_ALREADY_EXISTS)
        return 0;
    std::error_code ec;
    fs::create_directories(log.parent_path(), ec);
    rl_log_open(log.c_str(), "monitor");

    SECURITY_ATTRIBUTES mapSa{}, stopSa{};
    const bool mapSec = securityFor(L"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;AU)", mapSa);
    const bool stopSec = securityFor(L"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;AU)", stopSa);
    HANDLE map = CreateFileMappingW(INVALID_HANDLE_VALUE, mapSec ? &mapSa : nullptr, PAGE_READWRITE, 0,
                                    sizeof(Shared), kMapName);
    HANDLE stop = CreateEventW(stopSec ? &stopSa : nullptr, TRUE, FALSE, kStopName);
    if (mapSec)
        LocalFree(mapSa.lpSecurityDescriptor);
    if (stopSec)
        LocalFree(stopSa.lpSecurityDescriptor);
    if (stop)
        ResetEvent(stop); // left signaled by an earlier stop that is still open somewhere
    if (!map || !stop) {
        mlog(RL_LOG_ERROR, "frametime: shared memory failed (%lu)", GetLastError());
        return 1;
    }
    g_shared = static_cast<Shared*>(MapViewOfFile(map, FILE_MAP_WRITE, 0, 0, sizeof(Shared)));
    if (!g_shared) {
        mlog(RL_LOG_ERROR, "frametime: shared memory failed (%lu)", GetLastError());
        return 1;
    }
    std::memset(g_shared, 0, sizeof(Shared));
    g_shared->magic = kMagic;
    g_shared->version = kVersion;

    LARGE_INTEGER freq{};
    QueryPerformanceFrequency(&freq);
    g_qpcPerMs = static_cast<double>(freq.QuadPart) / 1000.0;

    // A session left by a helper that didn't get to stop it.
    stopSession();
    Properties p = makeProperties();
    TRACEHANDLE session = 0;
    ULONG st = StartTraceW(&session, kSessionName, &p.props);
    if (st != ERROR_SUCCESS) {
        // ERROR_ACCESS_DENIED (5): not running as administrator.
        mlog(RL_LOG_ERROR, "frametime: could not start the trace (%lu)", st);
        return 2;
    }
    const ULONG dxgi = enableProvider(session, kDxgi, {kDxgiPresentStart}, kPresentKeywords, true);
    const ULONG d3d9 = enableProvider(session, kD3D9, {kD3D9PresentStart}, kPresentKeywords, true);
    const ULONG krnl = enableProvider(session, kDxgKrnl,
                                      {kKrnlPresentInfo, kKrnlPresentHistory, kKrnlPresentHistoryDetailed},
                                      kKrnlKeywords, false);
    if (dxgi != ERROR_SUCCESS || d3d9 != ERROR_SUCCESS || krnl != ERROR_SUCCESS) {
        char buf[96];
        snprintf(buf, sizeof(buf), "frametime: providers dxgi=%lu d3d9=%lu kernel=%lu", dxgi, d3d9, krnl);
        rl_log_write(RL_LOG_WARN, buf);
    }

    EVENT_TRACE_LOGFILEW logfile{};
    logfile.LoggerName = const_cast<wchar_t*>(kSessionName);
    logfile.ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
    logfile.EventRecordCallback = onEvent;
    TRACEHANDLE trace = OpenTraceW(&logfile);
    if (trace == INVALID_PROCESSTRACE_HANDLE) {
        mlog(RL_LOG_ERROR, "frametime: could not open the trace (%lu)", GetLastError());
        stopSession();
        return 3;
    }
    // ProcessTrace blocks, calling onEvent, until the trace is closed.
    std::thread reader([&] { ProcessTrace(&trace, 1, nullptr, nullptr); });
    rl_log_write(RL_LOG_INFO, "frametime: measuring");

    // The CPU temperature, when PawnIO is installed. Tried again every
    // minute, so installing it later needs no restart.
    wchar_t exe[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    const fs::path module = fs::path(exe).parent_path() / L"pawnio" / L"AMDFamily17.bin";
    CpuTemp cpu;
    bool cpuOk = cpu.open(module);
    ULONGLONG nextCpuOpen = GetTickCount64() + 60000;
    unsigned tick = 0;

    // Follow the window in front; the app's Turn off sets the stop event.
    // Redline's own windows (the quick panel takes focus over the game)
    // keep the game measured.
    DWORD lastPid = 0;
    bool lastIsRedline = false;
    while (WaitForSingleObject(stop, 250) == WAIT_TIMEOUT) {
        DWORD pid = 0;
        if (HWND front = GetForegroundWindow())
            GetWindowThreadProcessId(front, &pid);
        if (pid != lastPid) {
            lastPid = pid;
            lastIsRedline = isRedline(pid);
        }
        if (!lastIsRedline)
            g_target.store(pid, std::memory_order_relaxed);
        const ULONGLONG now = GetTickCount64();
        g_shared->heartbeat = now;

        if (++tick % 4 != 0) // the temperature and power once a second
            continue;
        if (!cpuOk && now >= nextCpuOpen) {
            cpuOk = cpu.open(module);
            nextCpuOpen = now + 60000;
        }
        double celsius = 0;
        if (cpuOk && cpu.read(celsius)) {
            g_shared->cpuTemp = static_cast<LONG>(celsius * 100.0);
            g_shared->cpuTempTick = now;
        }
        double watts = 0;
        if (cpuOk && cpu.readPower(watts)) {
            g_shared->cpuPower = static_cast<LONG>(watts * 10.0);
            g_shared->cpuPowerTick = now;
        }
    }
    cpu.close();

    rl_log_write(RL_LOG_INFO, "frametime: stopping");
    CloseTrace(trace);
    stopSession();
    reader.join();
    UnmapViewOfFile(g_shared);
    CloseHandle(map);
    CloseHandle(stop);
    ReleaseMutex(mutex);
    return 0;
}

void frametimeStopMonitor()
{
    HANDLE stop = OpenEventW(EVENT_MODIFY_STATE, FALSE, kStopName);
    if (!stop)
        return; // not running
    SetEvent(stop);
    CloseHandle(stop);
    Sleep(1500); // it checks every 250 ms, then stops the trace and exits
}

bool cpuTempRead(double& celsius)
{
    if (!openView())
        return false;
    const Shared* s = g_view;
    if (s->magic != kMagic || s->version != kVersion)
        return false;
    const ULONGLONG now = GetTickCount64();
    if (now - s->heartbeat > 3000 || now - s->cpuTempTick > 3000 || s->cpuTemp <= 0)
        return false;
    celsius = s->cpuTemp / 100.0;
    return true;
}

bool cpuPowerRead(double& watts)
{
    if (!openView())
        return false;
    const Shared* s = g_view;
    if (s->magic != kMagic || s->version != kVersion)
        return false;
    const ULONGLONG now = GetTickCount64();
    if (now - s->heartbeat > 3000 || now - s->cpuPowerTick > 3000 || s->cpuPower <= 0)
        return false;
    watts = s->cpuPower / 10.0;
    return true;
}

bool frameStatsRead(size_t maxRecent, FrameStats& out)
{
    out = {};
    if (!openView())
        return false;
    const Shared* s = g_view;
    if (s->magic != kMagic || s->version != kVersion)
        return false;
    const ULONGLONG now = GetTickCount64();
    // The helper stopped, or nothing in front has drawn a frame lately.
    if (now - s->heartbeat > 3000 || now - s->lastFrame > 1000)
        return false;
    const LONG count = s->count;
    MemoryBarrier(); // the count before the values it covers
    const uint32_t n = static_cast<uint32_t>(std::min<LONG>(count, static_cast<LONG>(kRing) - 1));
    if (n < 2)
        return false;
    std::vector<float> frames(n);
    for (uint32_t i = 0; i < n; ++i)
        frames[i] = s->ms[static_cast<uint32_t>(count - static_cast<LONG>(n) + static_cast<LONG>(i)) % kRing];

    out.pid = static_cast<uint32_t>(s->pid);
    // Average over the latest second of frames.
    double sum = 0;
    size_t used = 0;
    for (size_t i = frames.size(); i-- > 0 && sum < 1000.0;) {
        sum += frames[i];
        ++used;
    }
    out.averageMs = used ? sum / static_cast<double>(used) : 0;
    // 1% low from the slowest 1% of every frame kept (up to ~1000 frames).
    std::vector<float> sorted = frames;
    std::sort(sorted.begin(), sorted.end());
    const size_t p99 = static_cast<size_t>(std::floor(0.99 * static_cast<double>(sorted.size() - 1)));
    out.low1Fps = sorted[p99] > 0 ? 1000.0 / sorted[p99] : 0;
    const size_t keep = std::min(maxRecent, frames.size());
    out.recent.assign(frames.end() - static_cast<std::ptrdiff_t>(keep), frames.end());
    return true;
}

} // namespace redline
