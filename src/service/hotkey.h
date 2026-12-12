// Global shortcut that also works inside games.
//
// RegisterHotKey is not enough: games that read the keyboard through raw
// input commonly pass RIDEV_NOHOTKEYS, which turns off every hotkey an
// application registered while the game has focus. A low-level keyboard
// hook sees keys before that, which is how Discord and similar apps keep
// their shortcuts working in games. It runs on its own thread so a slow
// driver call on the service's main thread can never delay typing.
//
// One limit remains: Windows does not deliver keys from a program running
// as administrator to a hook in a program that is not, so a game started
// "as administrator" will not see the shortcut.
#pragma once

#include <windows.h>

namespace redline {

// The shortcuts listened for: the overlay's and the quick panel's.
enum HotkeySlot : WPARAM { kHotkeyOverlay = 0, kHotkeyPanel = 1, kHotkeySlots = 2 };

// Posts `message` to `target` each time Ctrl+Alt+a slot's key is pressed,
// with the slot in wParam.
bool hotkeyStart(HWND target, UINT message);
// Changes a slot's key (a virtual-key code, 0 for none); Ctrl+Alt is fixed.
void hotkeySetKey(HotkeySlot slot, UINT key);
void hotkeyStop();

} // namespace redline
