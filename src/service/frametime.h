// Frame times of the game in front, measured frame by frame.
//
// The driver's FPS is an average over a second, which hides stutter. The
// time between one frame and the next comes from the events Windows logs
// each time a game presents a frame (Event Tracing for Windows, the same
// source PresentMon, CapFrameX and others use). Reading those events needs
// administrator rights, so a small helper does it: redline-service.exe
// --monitor, started at logon by a scheduled task with the highest
// privileges (the app sets it up). The helper writes the frame times into
// shared memory, and the tray service, running without elevation, reads
// them for the overlay.
//
// The helper also reads the CPU temperature, through PawnIO (cputemp.h).
//
// DirectX 9 to 12 games are measured by their DXGI and D3D9 present events;
// Vulkan and OpenGL games, which don't use either, by the graphics kernel's
// present events, which every API ends up in.
#pragma once

#include <windows.h>

#include <cstdint>
#include <filesystem>
#include <vector>

namespace redline {

// Runs the helper until the app turns it off or the user logs off, logging
// to log. Returns the process exit code.
int runFrametimeMonitor(const std::filesystem::path& log);

// Asks a running helper to stop (it can't simply be ended: it runs
// elevated). For the installer, before it replaces the files.
void frametimeStopMonitor();

struct FrameStats {
    uint32_t pid = 0;           // process measured
    std::vector<float> recent;  // the latest frame times, oldest first, in ms
    double averageMs = 0;       // over about the last second
    double low1Fps = 0;         // 1% low: the FPS of the slowest 1% of frames
};

// The CPU temperature the helper read through PawnIO (cputemp.h), in °C.
// False when the helper or PawnIO isn't running.
bool cpuTempRead(double& celsius);
// The CPU package power in watts, from the same helper (cputemp.h).
bool cpuPowerRead(double& watts);

// Reads the helper's latest numbers. False when the helper isn't running,
// or the game in front hasn't presented a frame for a moment.
bool frameStatsRead(size_t maxRecent, FrameStats& out);

} // namespace redline
