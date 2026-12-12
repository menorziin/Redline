#include "cputemp.h"

#include <windows.h>

#include <cstdint>
#include <cstdio>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>

#include "redline/redline.h"

namespace redline {
namespace {

// PawnIOLib.dll's functions (PawnIOLib.h, LGPL 2.1).
using OpenFn = HRESULT(WINAPI*)(PHANDLE handle);
using LoadFn = HRESULT(WINAPI*)(HANDLE handle, const UCHAR* blob, SIZE_T size);
using ExecuteFn = HRESULT(WINAPI*)(HANDLE handle, PCSTR name, const ULONG64* in, SIZE_T inSize, PULONG64 out,
                                   SIZE_T outSize, PSIZE_T returnSize);
using CloseFn = HRESULT(WINAPI*)(HANDLE handle);

// Tctl, the temperature AMD's own tools show (k10temp's
// ZEN_REPORTED_TEMP_CTRL).
constexpr ULONG64 kTctlRegister = 0x00059800;
// RAPL on Zen: the units (energy in bits 12:8, as 1/2^n J) and the
// package energy counter, bits 31:0.
constexpr unsigned long kMsrPowerUnit = 0xC0010299;
constexpr unsigned long kMsrPackageEnergy = 0xC001029B;

void plog(int32_t level, const char* fmt, unsigned long value = 0)
{
    char buf[160];
    snprintf(buf, sizeof(buf), fmt, value);
    rl_log_write(level, buf);
}

// Where the PawnIO setup put its files: the folder its uninstall entry
// names, or the default under Program Files.
std::filesystem::path pawnioDir()
{
    wchar_t buf[MAX_PATH] = {};
    DWORD size = sizeof(buf);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\PawnIO",
                     L"InstallLocation", RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY, nullptr, buf, &size) == ERROR_SUCCESS &&
        buf[0] != L'\0')
        return buf;
    wchar_t programFiles[MAX_PATH] = {};
    if (GetEnvironmentVariableW(L"ProgramW6432", programFiles, MAX_PATH) == 0)
        GetEnvironmentVariableW(L"ProgramFiles", programFiles, MAX_PATH);
    return std::filesystem::path(programFiles) / L"PawnIO";
}

} // namespace

bool CpuTemp::open(const std::filesystem::path& moduleFile)
{
    if (handle_)
        return true;
    // Tried again every minute: say why only the first time.
    const bool quiet = reported_;
    reported_ = true;
    auto plog = [quiet](int32_t level, const char* fmt, unsigned long value = 0) {
        if (!quiet)
            redline::plog(level, fmt, value);
    };
    auto note = [quiet](int32_t level, const char* text) {
        if (!quiet)
            rl_log_write(level, text);
    };
    const std::filesystem::path dll = pawnioDir() / L"PawnIOLib.dll";
    HMODULE lib = LoadLibraryExW(dll.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!lib) {
        plog(RL_LOG_INFO, "cpu temperature: PawnIO is not installed (%lu)", GetLastError());
        return false;
    }
    auto openFn = reinterpret_cast<OpenFn>(GetProcAddress(lib, "pawnio_open"));
    auto loadFn = reinterpret_cast<LoadFn>(GetProcAddress(lib, "pawnio_load"));
    auto executeFn = reinterpret_cast<ExecuteFn>(GetProcAddress(lib, "pawnio_execute"));
    auto closeFn = reinterpret_cast<CloseFn>(GetProcAddress(lib, "pawnio_close"));
    if (!openFn || !loadFn || !executeFn || !closeFn) {
        note(RL_LOG_WARN, "cpu temperature: PawnIOLib.dll is missing functions");
        FreeLibrary(lib);
        return false;
    }

    std::ifstream file(moduleFile, std::ios::binary);
    const std::vector<UCHAR> blob((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
    if (blob.empty()) {
        note(RL_LOG_WARN, "cpu temperature: the AMD module is missing");
        FreeLibrary(lib);
        return false;
    }

    HANDLE handle = nullptr;
    HRESULT hr = openFn(&handle);
    if (FAILED(hr)) {
        plog(RL_LOG_WARN, "cpu temperature: could not open PawnIO (0x%08lx)", static_cast<unsigned long>(hr));
        FreeLibrary(lib);
        return false;
    }
    // The module itself checks the CPU and refuses anything but AMD
    // family 17h to 1Ah.
    hr = loadFn(handle, blob.data(), blob.size());
    if (FAILED(hr)) {
        plog(RL_LOG_INFO, "cpu temperature: module not loaded, CPU not supported? (0x%08lx)",
             static_cast<unsigned long>(hr));
        closeFn(handle);
        FreeLibrary(lib);
        return false;
    }
    lib_ = lib;
    handle_ = handle;
    execute_ = reinterpret_cast<void*>(executeFn);
    close_ = reinterpret_cast<void*>(closeFn);
    reported_ = false;
    rl_log_write(RL_LOG_INFO, "cpu temperature: reading through PawnIO");
    return true;
}

bool CpuTemp::read(double& celsius)
{
    if (!handle_)
        return false;
    // Other tools reading PCI config space (LibreHardwareMonitor, HWiNFO...)
    // take this mutex too, as the module asks: the SMN index and data
    // registers are shared.
    static HANDLE pci = CreateMutexW(nullptr, FALSE, L"Global\\Access_PCI");
    if (pci) {
        const DWORD wait = WaitForSingleObject(pci, 100);
        if (wait != WAIT_OBJECT_0 && wait != WAIT_ABANDONED)
            return false;
    }
    const ULONG64 in = kTctlRegister;
    ULONG64 out = 0;
    SIZE_T returned = 0;
    const HRESULT hr =
        reinterpret_cast<ExecuteFn>(execute_)(static_cast<HANDLE>(handle_), "ioctl_read_smn", &in, 1, &out, 1, &returned);
    if (pci)
        ReleaseMutex(pci);
    if (FAILED(hr) || returned < 1)
        return false;
    // Bits 31:21 in 1/8 °C; the "range select" and "Tj select" cases read
    // 49 °C high (k10temp).
    const uint32_t reg = static_cast<uint32_t>(out);
    double t = ((reg >> 21) & 0x7FF) * 0.125;
    if ((reg & (1u << 19)) || ((reg >> 16) & 3) == 3)
        t -= 49.0;
    if (t <= 0 || t >= 150)
        return false;
    celsius = t;
    return true;
}

bool CpuTemp::readMsr(unsigned long msr, unsigned long long& value)
{
    if (!handle_)
        return false;
    const ULONG64 in = msr;
    ULONG64 out = 0;
    SIZE_T returned = 0;
    const HRESULT hr =
        reinterpret_cast<ExecuteFn>(execute_)(static_cast<HANDLE>(handle_), "ioctl_read_msr", &in, 1, &out, 1, &returned);
    if (FAILED(hr) || returned < 1)
        return false;
    value = out;
    return true;
}

bool CpuTemp::readPower(double& watts)
{
    if (energyUnit_ <= 0) {
        unsigned long long units = 0;
        if (!readMsr(kMsrPowerUnit, units))
            return false;
        energyUnit_ = 1.0 / static_cast<double>(1ull << ((units >> 8) & 0x1F));
    }
    unsigned long long raw = 0;
    if (!readMsr(kMsrPackageEnergy, raw))
        return false;
    LARGE_INTEGER now{}, freq{};
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&freq);
    const unsigned long energy = static_cast<unsigned long>(raw & 0xFFFFFFFFull);
    const bool first = !havePrevEnergy_;
    const unsigned long delta = energy - prevEnergy_; // wraps around like the counter
    const double seconds = static_cast<double>(now.QuadPart - prevEnergyTime_) / static_cast<double>(freq.QuadPart);
    havePrevEnergy_ = true;
    prevEnergy_ = energy;
    prevEnergyTime_ = now.QuadPart;
    if (first || seconds < 0.2)
        return false;
    const double w = delta * energyUnit_ / seconds;
    if (w <= 0 || w > 1000)
        return false;
    watts = w;
    return true;
}

void CpuTemp::close()
{
    if (handle_ && close_)
        reinterpret_cast<CloseFn>(close_)(static_cast<HANDLE>(handle_));
    if (lib_)
        FreeLibrary(static_cast<HMODULE>(lib_));
    handle_ = lib_ = execute_ = close_ = nullptr;
    energyUnit_ = 0;
    havePrevEnergy_ = false;
}

} // namespace redline
