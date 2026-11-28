using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinuiClicker;

/// <summary>鼠标按键。</summary>
public enum MouseButton
{
    Left,
    Middle,
    Right,
}

/// <summary>Win32 输入与全局热键封装。</summary>
internal static class Native
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SetCursorPos(int x, int y);

    [DllImport("winmm.dll")]
    internal static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    internal static extern uint timeEndPeriod(uint period);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;

    private static void SendMouse(uint flags)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags } },
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    /// <summary>熔断：为 true 时任何点击/按键注入都会被丢弃。</summary>
    public static volatile bool ClicksBlocked;
    public static volatile bool MacroBlocked;

    /// <summary>旧版点击兼容：用 mouse_event 代替 SendInput，部分老程序/游戏只认这个。</summary>
    public static volatile bool LegacyClickMode;

    private static void SendButtonEvent(uint flags)
    {
        if (LegacyClickMode) mouse_event(flags, 0, 0, 0, IntPtr.Zero);
        else SendMouse(flags);
    }

    /// <summary>在当前光标位置点击一次。</summary>
    public static void Click(MouseButton button)
    {
        if (ClicksBlocked) return;
        switch (button)
        {
            case MouseButton.Left:
                SendButtonEvent(MOUSEEVENTF_LEFTDOWN);
                SendButtonEvent(MOUSEEVENTF_LEFTUP);
                break;
            case MouseButton.Middle:
                SendButtonEvent(MOUSEEVENTF_MIDDLEDOWN);
                SendButtonEvent(MOUSEEVENTF_MIDDLEUP);
                break;
            case MouseButton.Right:
                SendButtonEvent(MOUSEEVENTF_RIGHTDOWN);
                SendButtonEvent(MOUSEEVENTF_RIGHTUP);
                break;
        }
    }

    /// <summary>按下鼠标键（不松开），用于长按模式。</summary>
    public static void MouseDown(MouseButton button)
    {
        if (ClicksBlocked) return;
        SendButtonEvent(button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTDOWN,
            MouseButton.Middle => MOUSEEVENTF_MIDDLEDOWN,
            _ => MOUSEEVENTF_RIGHTDOWN,
        });
    }

    /// <summary>松开鼠标键。刻意不受熔断限制：紧急停止时要保证按键一定被释放。</summary>
    public static void MouseUp(MouseButton button)
    {
        SendButtonEvent(button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTUP,
            MouseButton.Middle => MOUSEEVENTF_MIDDLEUP,
            _ => MOUSEEVENTF_RIGHTUP,
        });
    }

    /// <summary>把光标移到指定位置（不点击）。</summary>
    public static void MoveTo(int x, int y)
    {
        SetCursorPos(x, y);
    }

    /// <summary>释放所有鼠标键，防止紧急停止时长按卡住。</summary>
    public static void ReleaseAllButtons()
    {
        SendMouse(MOUSEEVENTF_LEFTUP);
        SendMouse(MOUSEEVENTF_RIGHTUP);
        SendMouse(MOUSEEVENTF_MIDDLEUP);
    }

    /// <summary>把光标移到指定坐标后点击一次。</summary>
    public static void ClickAt(int x, int y, MouseButton button)
    {
        if (MacroBlocked) return;

        // 游戏锁定光标时 SetCursorPos 无效：此时不改位置，直接在当前位置点击
        SetCursorPos(x, y);
        Thread.Sleep(2);

        var current = GetCursorPosition();
        var locked = Math.Abs(current.X - x) > 2 || Math.Abs(current.Y - y) > 2;
        if (locked)
        {
            Log.Write("光标被锁定，改为在当前光标处点击");
        }

        Click(button);
    }

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, int data, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint KEYEVENTF_EXTENDED = 0x0001;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>读取当前光标位置。</summary>
    public static System.Drawing.Point GetCursorPosition()
    {
        GetCursorPos(out var point);
        return new System.Drawing.Point(point.X, point.Y);
    }

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    /// <summary>主屏边界。</summary>
    public static System.Drawing.Rectangle PrimaryScreenBounds()
        => new(0, 0, Math.Max(1, GetSystemMetrics(0)), Math.Max(1, GetSystemMetrics(1)));

    /// <summary>执行一次按键（带修饰键）。</summary>
    public static void PressKey(uint virtualKey, uint modifiers)
    {
        if (MacroBlocked) return;
        var keys = new List<ushort>();
        if ((modifiers & 2) != 0) keys.Add(0x11); // Ctrl
        if ((modifiers & 1) != 0) keys.Add(0x12); // Alt
        if ((modifiers & 4) != 0) keys.Add(0x10); // Shift

        foreach (var key in keys) SendKey(key, true);
        SendKey((ushort)virtualKey, true);
        SendKey((ushort)virtualKey, false);
        for (var i = keys.Count - 1; i >= 0; i--) SendKey(keys[i], false);
    }

    private static void SendKey(ushort virtualKey, bool down)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    dwFlags = down ? 0u : KEYEVENTF_KEYUP,
                },
            },
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    /// <summary>滚轮滚动。</summary>
    public static void Scroll(string direction, int notches, int x, int y)
    {
        if (MacroBlocked) return;
        if (x != 0 || y != 0) SetCursorPos(x, y);
        var amount = Math.Max(1, notches) * 120;
        if (string.Equals(direction, "Up", StringComparison.OrdinalIgnoreCase))
        {
            mouse_event(0x0800, 0, 0, amount, IntPtr.Zero);
        }
        else
        {
            mouse_event(0x0800, 0, 0, -amount, IntPtr.Zero);
        }
    }

    /// <summary>按固定间隔执行动作，间隔用忙等 + Sleep(1) 保证精度。</summary>
    public static void RunLoop(Action action, Func<int> intervalMs, CancellationToken token)
    {
        timeBeginPeriod(1);
        try
        {
            while (!token.IsCancellationRequested)
            {
                var started = Stopwatch.GetTimestamp();
                action();
                var target = intervalMs();
                if (target <= 0) continue;
                while (!token.IsCancellationRequested)
                {
                    var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (elapsed >= target) break;
                    Thread.Sleep(1);
                }
            }
        }
        finally
        {
            timeEndPeriod(1);
        }
    }
}



