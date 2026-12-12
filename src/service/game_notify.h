// In-game notice that FSR 4 is available, like the one AMD Software shows
// when a game starts.
//
// Nothing is injected into the game: the service notices a new foreground
// window, looks next to its executable for the FidelityFX DLLs that the
// driver upgrade works with, and shows a small topmost, click-through
// window in the corner of that monitor. It shows over borderless and
// windowed games (nearly every DX12 game today) but not over exclusive
// fullscreen.
#pragma once

#include <windows.h>

namespace redline {

struct GameNotifyText {
    const wchar_t* title;        // "AMD FSR 4"
    const wchar_t* upscaling;    // FSR 4 upscaling is available
    const wchar_t* both;         // FSR 4 and ML frame generation are available
    const wchar_t* turnedOff;    // the game supports it but the upgrade is off
};

// enabled() is asked each time a game shows up, so the setting applies
// without restarting the service.
void gameNotifyStart(HINSTANCE instance, bool (*enabled)());
void gameNotifySetText(const GameNotifyText& text);
void gameNotifyStop();

// Puts the notice back on top if it's showing; called by the overlay when
// it appears, so it never covers a notice already on screen.
void gameNotifyRaise();

} // namespace redline
