#include "hotkey.h"

#include <atomic>

namespace redline {
namespace {

std::atomic<UINT> g_keys[kHotkeySlots]{};
HWND g_target = nullptr;
UINT g_message = 0;
HANDLE g_thread = nullptr;
DWORD g_threadId = 0;
HHOOK g_hook = nullptr;
UINT g_heldKey = 0; // a shortcut's key is down: ignore auto-repeat until it is released

bool down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

LRESULT CALLBACK keyboardProc(int code, WPARAM wp, LPARAM lp)
{
    if (code == HC_ACTION) {
        const auto* info = reinterpret_cast<const KBDLLHOOKSTRUCT*>(lp);
        // Keys sent by other programs (SendInput) are left alone.
        for (WPARAM slot = 0; slot < kHotkeySlots && !(info->flags & LLKHF_INJECTED); ++slot) {
            const UINT key = g_keys[slot].load();
            if (key == 0 || info->vkCode != key)
                continue;
            const bool press = wp == WM_KEYDOWN || wp == WM_SYSKEYDOWN;
            const bool release = wp == WM_KEYUP || wp == WM_SYSKEYUP;
            const bool combo = down(VK_CONTROL) && down(VK_MENU) && !down(VK_SHIFT) && !down(VK_LWIN) &&
                               !down(VK_RWIN);
            if (press && combo) {
                if (g_heldKey != key) {
                    g_heldKey = key;
                    PostMessageW(g_target, g_message, slot, 0);
                }
                return 1; // the game does not get the key, as with a normal hotkey
            }
            if (release && g_heldKey == key) {
                g_heldKey = 0;
                return 1;
            }
        }
    }
    return CallNextHookEx(g_hook, code, wp, lp);
}

DWORD WINAPI hookThread(LPVOID)
{
    g_hook = SetWindowsHookExW(WH_KEYBOARD_LL, keyboardProc, GetModuleHandleW(nullptr), 0);
    MSG msg;
    // The hook is called through this thread's message loop; it stays here
    // until hotkeyStop posts WM_QUIT.
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
    }
    if (g_hook)
        UnhookWindowsHookEx(g_hook);
    g_hook = nullptr;
    return 0;
}

} // namespace

bool hotkeyStart(HWND target, UINT message)
{
    if (g_thread)
        return true;
    g_target = target;
    g_message = message;
    g_thread = CreateThread(nullptr, 0, hookThread, nullptr, 0, &g_threadId);
    return g_thread != nullptr;
}

void hotkeySetKey(HotkeySlot slot, UINT key)
{
    if (slot < kHotkeySlots)
        g_keys[slot].store(key);
}

void hotkeyStop()
{
    if (!g_thread)
        return;
    PostThreadMessageW(g_threadId, WM_QUIT, 0, 0);
    WaitForSingleObject(g_thread, 2000);
    CloseHandle(g_thread);
    g_thread = nullptr;
    g_threadId = 0;
}

} // namespace redline
