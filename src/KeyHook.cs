using System.Runtime.InteropServices;

namespace WinuiClicker;

/// <summary>简单的文件日志，方便排查。</summary>
internal static class Log
{
    private static readonly object Sync = new();
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Data", "app.log");

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                var dir = Path.GetDirectoryName(FilePath)!;
                Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不影响功能
        }
    }
}

/// <summary>
/// 低层键盘钩子（WH_KEYBOARD_LL）监听全局按键。
/// 不依赖窗口消息，WinUI 3 下也能稳定收到。
/// </summary>
internal sealed class KeyHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint WM_QUIT = 0x0012;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private readonly HashSet<uint> _watched;
    private readonly object _watchedLock = new();
    private readonly HookProc _proc;
    private IntPtr _hook;
    private Thread? _thread;
    private uint _threadId;
    private bool _disposed;

    public event Action<uint>? KeyDown;

    public KeyHook(IEnumerable<uint> virtualKeys)
    {
        _watched = new HashSet<uint>(virtualKeys);
        _watchedLock = new object();
        _proc = OnHook;
    }

    /// <summary>运行中更新监听键，避免重复安装钩子。</summary>
    public void UpdateKeys(IEnumerable<uint> virtualKeys)
    {
        lock (_watchedLock)
        {
            _watched.Clear();
            foreach (var key in virtualKeys) _watched.Add(key);
        }
    }

    public void Start()
    {
        _thread = new Thread(ThreadProc) { IsBackground = true, Name = "key-hook" };
        _thread.Start();
    }

    private void ThreadProc()
    {
        _threadId = GetCurrentThreadId();
        var module = GetModuleHandle(null);
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, module, 0);
        Log.Write($"KeyHook 安装: hook={_hook} err={Marshal.GetLastWin32Error()}");

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            // 低层钩子靠消息循环维持，这里不需要分发具体消息
        }

        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private IntPtr OnHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                bool watch;
                lock (_watchedLock) { watch = _watched.Count == 0 || _watched.Contains(data.vkCode); }
                if (watch)
                {
                    Log.Write($"KeyHook 捕获 vk=0x{data.vkCode:X2}");
                    KeyDown?.Invoke(data.vkCode);
                }
            }
        }
        catch
        {
            // 钩子回调里不允许抛异常
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // 退出阶段忽略
        }
    }
}


