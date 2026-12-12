// CPU temperature through PawnIO, for AMD Ryzen.
//
// Windows gives no CPU temperature to normal programs; Ryzen keeps it in
// a register (SMN 0x59800, "Tctl") only a kernel driver can reach. PawnIO
// (pawnio.eu, by namazso) is a signed driver that runs small signed
// modules; its official AMDFamily17 module reads that register for
// families 17h to 1Ah (Ryzen 1000 to 9000). The driver is installed
// separately, from the app; Redline ships the module next to its files
// (pawnio\AMDFamily17.bin) and talks to the driver through PawnIOLib.dll,
// which comes with it.
//
// The same module also reads the CPU's energy counter (RAPL, MSR
// 0xC001029B), from which readPower works out the package power, as
// LibreHardwareMonitor does.
//
// Used by the elevated frame time helper (frametime.cpp): loading a module
// needs administrator rights.
#pragma once

#include <filesystem>

namespace redline {

class CpuTemp {
public:
    // Loads PawnIO and the module. False (and logged once) when PawnIO
    // isn't installed, the module is missing or the CPU isn't supported.
    bool open(const std::filesystem::path& moduleFile);
    // Tctl in °C, as AMD Software and k10temp report it.
    bool read(double& celsius);
    // Package power in watts over the time since the previous call. The
    // first call only starts the count and returns false.
    bool readPower(double& watts);
    void close();
    ~CpuTemp() { close(); }

private:
    void* lib_ = nullptr;    // HMODULE of PawnIOLib.dll
    void* handle_ = nullptr; // PawnIO handle
    void* execute_ = nullptr; // pawnio_execute
    void* close_ = nullptr;   // pawnio_close
    bool reported_ = false;   // a failure is logged once, not at every retry

    bool readMsr(unsigned long msr, unsigned long long& value);
    double energyUnit_ = 0;      // joules per count of the energy counter
    bool havePrevEnergy_ = false;
    unsigned long prevEnergy_ = 0; // the counter is 32 bits and wraps
    long long prevEnergyTime_ = 0; // QueryPerformanceCounter
};

} // namespace redline
