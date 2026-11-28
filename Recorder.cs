using System.Runtime.InteropServices;

namespace WinuiClicker;

/// <summary>录制到的一条输入事件。</summary>
public enum RecordedKind
{
    MouseClick,
    MouseScroll,
    KeyPress,
    MouseMove,
}

public sealed record RecordedEvent(
    RecordedKind Kind,
    long ElapsedMs,
    int X,
    int Y,
    string Operation,
    uint VirtualKey,
    int Notches = 0,
    uint Modifiers = 0);

/// <summary>
/// 录制鼠标点击/滚轮与键盘按键（低级钩子）。
/// 只在录制期间安装，停止即卸载，绝不注入输入。
/// </summary>
public sealed class InputRecorder : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;

    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint WM_QUIT = 0x0012;

    private const int MaxEvents = 20000;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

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
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private readonly List<RecordedEvent> _events = new();
    private readonly HashSet<uint> _ignoredKeys = new();
    private readonly object _sync = new();

    private HookProc? _mouseProc;
    private HookProc? _keyProc;
    private IntPtr _mouseHook;
    private IntPtr _keyHook;
    private Thread? _thread;
    private uint _threadId;
    private long _startTick;
    private volatile bool _running;
    private volatile bool _recordWheel = true;
    private volatile bool _recordKeys = true;
    private volatile bool _recordMouseMove;

    private long _lastMoveTick;
    private int _lastMoveX = int.MinValue;
    private int _lastMoveY = int.MinValue;

    private uint _lastKeyDown;
    private bool _keyHeld;
    private uint _modifiers;

    private bool _disposed;

    public int EventCount
    {
        get { lock (_sync) return _events.Count; }
    }

    public IReadOnlyList<RecordedEvent> Events
    {
        get { lock (_sync) return _events.ToArray(); }
    }

    public bool IsRecording => _running;

    /// <summary>开始录制；ignoredKeys 里的键不会被记录（用于排除热键）。</summary>
    public void Start(IEnumerable<uint> ignoredKeys, bool recordWheel = true, bool recordKeys = true, bool recordMouseMove = false)
    {
        _ignoredKeys.Clear();
        foreach (var key in ignoredKeys) _ignoredKeys.Add(key);
        _recordWheel = recordWheel;
        _recordKeys = recordKeys;
        _recordMouseMove = recordMouseMove;
        _lastMoveTick = 0;
        _lastMoveX = int.MinValue;
        _lastMoveY = int.MinValue;

        lock (_sync) _events.Clear();
        _modifiers = 0;
        _keyHeld = false;
        _lastKeyDown = 0;
        _startTick = Environment.TickCount64;
        _running = true;

        _mouseProc = OnMouseHook;
        _keyProc = OnKeyHook;

        _thread = new Thread(HookThread) { IsBackground = true, Name = "recorder-hooks" };
        _thread.Start();

        for (var i = 0; i < 40 && _threadId == 0; i++) Thread.Sleep(5);
    }

    private void HookThread()
    {
        _threadId = GetCurrentThreadId();
        var module = GetModuleHandle(null);

        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc!, module, 0);
        _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc!, module, 0);

        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
        {
        }

        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
        _mouseHook = IntPtr.Zero;
        _keyHook = IntPtr.Zero;
    }

    private IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (_running && nCode >= 0)
            {
                switch ((int)wParam)
                {
                    case WM_LBUTTONDOWN:
                    case WM_RBUTTONDOWN:
                    case WM_MBUTTONDOWN:
                        {
                            var operation = (int)wParam == WM_LBUTTONDOWN ? "Click"
                                : (int)wParam == WM_RBUTTONDOWN ? "RightClick" : "MiddleClick";
                            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                            Add(new RecordedEvent(RecordedKind.MouseClick,
                                Environment.TickCount64 - _startTick, data.pt.X, data.pt.Y, operation, 0));
                            break;
                        }
                    case WM_MOUSEMOVE:
                        {
                            if (!_recordMouseMove) break;

                            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                            var now = Environment.TickCount64;
                            var moved = Math.Abs(data.pt.X - _lastMoveX) >= 3 || Math.Abs(data.pt.Y - _lastMoveY) >= 3;

                            // 13ms 或 3 像素才记一个点，避免轨迹文件爆炸
                            if (now - _lastMoveTick >= 13 || moved)
                            {
                                _lastMoveTick = now;
                                _lastMoveX = data.pt.X;
                                _lastMoveY = data.pt.Y;
                                Add(new RecordedEvent(RecordedKind.MouseMove,
                                    now - _startTick, data.pt.X, data.pt.Y, "Move", 0));
                            }

                            break;
                        }
                    case WM_MOUSEWHEEL:
                        {
                            if (!_recordWheel) break;
                            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                            var delta = (short)((data.mouseData >> 16) & 0xFFFF);
                            if (delta == 0) break;
                            var notches = Math.Max(1, Math.Abs(delta) / 120);
                            Add(new RecordedEvent(RecordedKind.MouseScroll,
                                Environment.TickCount64 - _startTick, data.pt.X, data.pt.Y,
                                delta > 0 ? "Up" : "Down", 0, notches));
                            break;
                        }
                }
            }
        }
        catch
        {
            // 钩子回调里绝不能抛异常
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    private static uint ModifierMask(uint vk) => vk switch
    {
        0x10 or 0xA0 or 0xA1 => 4u,   // Shift
        0x11 or 0xA2 or 0xA3 => 2u,   // Ctrl
        0x12 or 0xA4 or 0xA5 => 1u,   // Alt
        _ => 0u,
    };

    private IntPtr OnKeyHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (_running && _recordKeys && nCode >= 0)
            {
                var message = (int)wParam;
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var vk = data.vkCode;

                if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
                {
                    if (IsModifier(vk))
                    {
                        _modifiers |= ModifierMask(vk);
                    }
                    else if (!_ignoredKeys.Contains(vk))
                    {
                        // 抑制系统按键重复：同一键未抬起前只记一次
                        var repeated = _keyHeld && vk == _lastKeyDown;
                        if (!repeated)
                        {
                            Add(new RecordedEvent(RecordedKind.KeyPress,
                                Environment.TickCount64 - _startTick, 0, 0, "Click", vk, 0, _modifiers));
                            _lastKeyDown = vk;
                            _keyHeld = true;
                        }
                    }
                }
                else if (message == WM_KEYUP || message == WM_SYSKEYUP)
                {
                    if (IsModifier(vk))
                    {
                        _modifiers &= ~ModifierMask(vk);
                    }
                    else if (vk == _lastKeyDown)
                    {
                        _keyHeld = false;
                    }
                }
            }
        }
        catch
        {
        }

        return CallNextHookEx(_keyHook, nCode, wParam, lParam);
    }

    private void Add(RecordedEvent item)
    {
        lock (_sync)
        {
            if (_events.Count >= MaxEvents) return;
            _events.Add(item);
        }
    }

    /// <summary>当前按下的修饰键掩码（Ctrl=2 / Alt=1 / Shift=4）。</summary>
    public uint CurrentModifiers => _modifiers;

    public void Stop()
    {
        if (!_running) return;
        _running = false;

        try { PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
        catch { }

        _thread?.Join(1500);
        _thread = null;
        _threadId = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
