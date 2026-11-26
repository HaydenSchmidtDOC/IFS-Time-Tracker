using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace TimeTracker.App.Interop;

/// <summary>Global Ctrl+Alt+wheel for the quick switcher (WH_MOUSE_LL). Runs on its own thread
/// with its own message loop: a low-level hook on the UI thread would make every mouse in the
/// system stutter whenever the UI is busy. The callback only reads key state and posts to the UI.</summary>
public sealed class MouseWheelHook : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly HookProc _proc; // kept alive: the OS holds only a raw pointer to it
    private readonly Thread _thread;
    private uint _threadId;

    /// <summary>Set by the UI while the switcher is open; Ctrl+wheel then scrolls it.</summary>
    public volatile bool SwitcherOpen;

    /// <summary>Ctrl+Alt+wheel with the switcher closed: (delta, physical cursor x, y). UI thread.</summary>
    public event Action<int, int, int>? OpenRequested;

    /// <summary>Ctrl+wheel while the switcher is open: delta. UI thread.</summary>
    public event Action<int>? Scrolled;

    public MouseWheelHook(Dispatcher ui)
    {
        _ui = ui;
        _proc = Callback;
        _thread = new Thread(Run) { IsBackground = true, Name = "Wheel hook" };
        _thread.Start();
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) return;
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnhookWindowsHookEx(hook);
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam == WM_MOUSEWHEEL && Down(VK_CONTROL))
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            int delta = (short)((data.mouseData >> 16) & 0xFFFF);
            if (SwitcherOpen)
            {
                _ui.BeginInvoke(() => Scrolled?.Invoke(delta));
                return 1; // swallowed: don't also zoom whatever is under the mouse
            }
            if (Down(VK_MENU))
            {
                SwitcherOpen = true; // a second notch before the UI catches up mustn't open another
                _ui.BeginInvoke(() => OpenRequested?.Invoke(delta, data.x, data.y));
                return 1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private const int WH_MOUSE_LL = 14, VK_CONTROL = 0x11, VK_MENU = 0x12;
    private const uint WM_QUIT = 0x0012;
    private static readonly IntPtr WM_MOUSEWHEEL = 0x020A;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
