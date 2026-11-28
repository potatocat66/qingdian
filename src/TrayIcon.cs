using System.Runtime.InteropServices;

namespace WinuiClicker;

/// <summary>
/// 轻量托盘图标：只用 Shell_NotifyIcon，不额外引入任何依赖。
/// 图标挂在主窗口句柄上，窗口隐藏时依然可用。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    public const int WM_TRAYICON = 0x8000 + 1;   // WM_APP + 1

    private const int NIM_ADD = 0;
    private const int NIM_MODIFY = 1;
    private const int NIM_DELETE = 2;

    private const uint NIF_MESSAGE = 0x1;
    private const uint NIF_ICON = 0x2;
    private const uint NIF_TIP = 0x4;
    private const uint NIF_INFO = 0x10;

    private const uint NIIF_INFO = 0x1;

    private const int IDI_APPLICATION = 32512;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x10;
    private const uint LR_DEFAULTSIZE = 0x40;

    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;

    private const uint MF_STRING = 0x0;
    private const uint MF_GRAYED = 0x1;
    private const uint MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2;
    private const uint TPM_RETURNCMD = 0x100;
    private const uint TPM_NONOTIFY = 0x80;

    private const int CmdShow = 1;
    private const int CmdToggleClick = 2;
    private const int CmdToggleMacro = 3;
    private const int CmdExit = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr iconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInstance, string name, uint type, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, IntPtr id, string text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private IntPtr _icon;
    private IntPtr _hwnd;
    private bool _added;
    private bool _disposed;
    private bool _iconFromFile;

    public Action? ShowRequested { get; set; }
    public Action? ToggleClickRequested { get; set; }
    public Action? ToggleMacroRequested { get; set; }
    public Action? ExitRequested { get; set; }

    /// <summary>当前状态，用于生成托盘菜单文字。</summary>
    public bool ClickRunning { get; set; }
    public bool MacroRunning { get; set; }
    public string ClickHotkeyLabel { get; set; } = "F8";
    public string MacroHotkeyLabel { get; set; } = "F9";
    public string StatusText { get; set; } = "空闲";

    public void Add(IntPtr hwnd, string tooltip, string? iconPath = null)
    {
        if (_added) return;

        _hwnd = hwnd;
        _icon = !string.IsNullOrEmpty(iconPath) && File.Exists(iconPath)
            ? LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE)
            : LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION);

        if (_icon == IntPtr.Zero) _icon = LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
        _iconFromFile = !string.IsNullOrEmpty(iconPath) && File.Exists(iconPath);
        var data = CreateData(hwnd, tooltip);
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = WM_TRAYICON;
        data.hIcon = _icon;

        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    /// <summary>资源管理器重启后重新添加。</summary>
    public void ReAdd(IntPtr hwnd, string tooltip)
    {
        if (!_added) return;

        var data = CreateData(hwnd, tooltip);
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = WM_TRAYICON;
        data.hIcon = _icon;
        Shell_NotifyIcon(NIM_ADD, ref data);
    }

    public void UpdateTooltip(IntPtr hwnd, string tooltip)
    {
        if (!_added || _disposed) return;
        var data = CreateData(hwnd, tooltip);
        data.uFlags = NIF_TIP;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>首次隐藏到托盘时弹一次气泡提示。</summary>
    public void ShowBalloon(IntPtr hwnd, string title, string text)
    {
        if (!_added || _disposed) return;

        var data = CreateData(hwnd, string.Empty);
        data.uFlags = NIF_INFO;
        data.szInfoTitle = title.Length > 60 ? title[..60] : title;
        data.szInfo = text.Length > 240 ? text[..240] : text;
        data.dwInfoFlags = NIIF_INFO;
        data.uVersion = 1;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Remove()
    {
        if (!_added) return;
        var data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = false;
    }

    /// <summary>处理托盘回调消息；返回 true 表示已处理。</summary>
    public bool HandleMessage(IntPtr hwnd, int message, IntPtr lParam)
    {
        if (message != WM_TRAYICON) return false;

        var mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
        switch (mouseMessage)
        {
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
                ShowRequested?.Invoke();
                break;

            case WM_RBUTTONUP:
                ShowMenu(hwnd);
                break;
        }

        return true;
    }

    private void ShowMenu(IntPtr hwnd)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            AppendMenu(menu, MF_STRING, (IntPtr)CmdShow, Localization.T("显示主窗口"));
            AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, string.Empty);
            AppendMenu(menu, MF_STRING, (IntPtr)CmdToggleClick,
                Localization.T(ClickRunning ? "停止连点" : "开始连点") + (Localization.IsEnglish ? $" ({ClickHotkeyLabel})" : $"（{ClickHotkeyLabel}）"));
            AppendMenu(menu, MF_STRING, (IntPtr)CmdToggleMacro,
                Localization.T(MacroRunning ? "停止宏" : "开始宏") + (Localization.IsEnglish ? $" ({MacroHotkeyLabel})" : $"（{MacroHotkeyLabel}）"));
            AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, string.Empty);
            AppendMenu(menu, MF_STRING | MF_GRAYED, IntPtr.Zero, Localization.T("当前：") + StatusText);
            AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, string.Empty);
            AppendMenu(menu, MF_STRING, (IntPtr)CmdExit, Localization.T("退出"));

            GetCursorPos(out var point);
            SetForegroundWindow(hwnd);   // 否则点空白处菜单不消失

            var command = TrackPopupMenu(
                menu,
                TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                point.X,
                point.Y,
                0,
                hwnd,
                IntPtr.Zero);

            PostMessage(hwnd, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);

            switch (command)
            {
                case CmdShow:
                    ShowRequested?.Invoke();
                    break;
                case CmdToggleClick:
                    ToggleClickRequested?.Invoke();
                    break;
                case CmdToggleMacro:
                    ToggleMacroRequested?.Invoke();
                    break;
                case CmdExit:
                    ExitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static NOTIFYICONDATA CreateData(IntPtr hwnd, string tooltip) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = hwnd,
        uID = 1,
        szTip = tooltip.Length > 120 ? tooltip[..120] : tooltip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Remove();

        if (_iconFromFile && _icon != IntPtr.Zero)
        {
            try { DestroyIcon(_icon); } catch { }
        }

        _icon = IntPtr.Zero;
    }
}

