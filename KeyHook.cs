using System.Runtime.InteropServices;

namespace BrimDeck.KeyCount;

// WH_KEYBOARD_LL delivers its callback through the message queue of the installing thread, so the hook owns a
// dedicated pump thread. The UI thread never sits inside the callback.
internal sealed class KeyHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    private const uint WM_QUIT = 0x0012;
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr GetModuleHandle(string? name);

    private readonly Action<int> _onKey;
    private readonly ManualResetEventSlim _installed = new();
    private HookProc? _callback;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private bool _disposed;

    internal int Failure { get; private set; }

    internal KeyHook(Action<int> onKey)
    {
        _onKey = onKey;
        _thread = new Thread(Run) { IsBackground = true, Name = "KeyCount keyboard hook" };
        _thread.Start();
        if (!_installed.Wait(TimeSpan.FromSeconds(5))) Failure = -1;
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        _callback = Callback; // kept alive for as long as the hook is installed
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Failure = Marshal.GetLastWin32Error();
        _installed.Set();
        if (_hook == IntPtr.Zero) return;
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            long message = (long)wParam;
            if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
            {
                // KBDLLHOOKSTRUCT starts with the virtual-key code; nothing else is needed here.
                try { _onKey(Marshal.ReadInt32(lParam)); }
                catch { /* a counter fault must never block the keyboard */ }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(1000);
        _thread = null;
        _callback = null;
        _installed.Dispose();
    }
}
