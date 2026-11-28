using System.Text.Json;

namespace WinuiClicker;

/// <summary>可配置项，保存到程序目录的 settings.json。</summary>
public sealed class AppSettings
{
    /// <summary>连点开关热键（虚拟键码），默认 F8。</summary>
    public uint ClickHotkey { get; set; } = 0x77;

    /// <summary>宏开关热键，默认 F9（F2 在部分游戏里是截图/其他功能）。</summary>
    public uint MacroHotkey { get; set; } = 0x78;

    /// <summary>紧急停止热键，默认 F12（Esc 在多数游戏里会呼出菜单，不适合）。</summary>
    public uint EmergencyHotkey { get; set; } = 0x7B;

    /// <summary>宏起跑前的倒计时秒数（给用户反悔时间）。</summary>
    public int MacroCountdownSeconds { get; set; } = 2;

    /// <summary>连点默认间隔（毫秒）。</summary>
    public int DefaultClickIntervalMs { get; set; } = 100;

    /// <summary>连点次数上限，0 表示无限。</summary>
    public int ClickLimit { get; set; } = 0;

    /// <summary>主题：System / Light / Dark。</summary>
    public string Theme { get; set; } = "System";

    /// <summary>界面语言：zh（简体中文）/ en（English），重启后生效。</summary>
    public string Language { get; set; } = "zh";

    /// <summary>是否为连点启动也加倒计时。</summary>
    public bool ClickCountdown { get; set; }

    /// <summary>上次选中的宏名（避免默认选中第一项导致误跑）。</summary>
    public string LastMacroName { get; set; } = string.Empty;

    /// <summary>窗口位置与大小（记忆上次）。</summary>
    public int WindowX { get; set; } = int.MinValue;
    public int WindowY { get; set; } = int.MinValue;
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }

    /// <summary>强调色（#RRGGBB），用于按钮与高亮。</summary>
    public string AccentColor { get; set; } = "#0F6CBD";

    /// <summary>登录 Windows 后自动启动。</summary>
    public bool AutoStart { get; set; }

    /// <summary>关闭窗口时隐藏到托盘（后台继续运行）。</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>启动后直接隐藏到托盘。</summary>
    public bool StartMinimized { get; set; }

    /// <summary>是否已完成首次启动引导。</summary>
    public bool OnboardingDone { get; set; }

    /// <summary>是否已经提示过「已隐藏到托盘」。</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>窗口置顶显示。</summary>
    public bool Topmost { get; set; }

    /// <summary>开始连点/宏时自动隐藏到托盘。</summary>
    public bool AutoHideOnRun { get; set; }

    /// <summary>提示音类型：0x40 信息 / 0x30 警告 / 0x10 错误。</summary>
    public int BeepKind { get; set; } = 0x40;

    /// <summary>录制保存完成后自动回放。</summary>
    public bool AutoReplayAfterRecording { get; set; }

    /// <summary>旧版点击兼容（mouse_event），供老程序/老游戏使用。</summary>
    public bool LegacyClickCompat { get; set; }

    /// <summary>开始/停止时播放提示音。</summary>
    public bool SoundFeedback { get; set; } = true;

    /// <summary>上次停留的页签。</summary>
    public int LastTabIndex { get; set; }

    /// <summary>录制前的倒计时秒数（0 表示立即开始）。</summary>
    public int RecordCountdownSeconds { get; set; } = 3;

    /// <summary>录制时是否记录滚轮。</summary>
    public bool RecordWheel { get; set; } = true;

    /// <summary>录制时是否记录键盘。</summary>
    public bool RecordKeys { get; set; } = true;

    /// <summary>录制时是否记录鼠标移动轨迹。</summary>
    public bool RecordMouseMove { get; set; }

    /// <summary>录制后是否自动简化轨迹（去掉近似直线上的冗余点）。</summary>
    public bool SimplifyRecording { get; set; } = true;

    /// <summary>连点间隔随机抖动（毫秒，0 表示固定）。</summary>
    public int ClickJitterMs { get; set; }

    /// <summary>连点位置随机抖动（像素，0 表示原点）。</summary>
    public int ClickJitterPx { get; set; }

    /// <summary>上次使用的连点间隔（重启后恢复）。</summary>
    public int LastIntervalMs { get; set; } = 100;

    /// <summary>点击模式：Single / Double / Hold / Alternate / Burst。</summary>
    public string ClickMode { get; set; } = "Single";

    /// <summary>双击模式下两次点击的间隔（毫秒）。</summary>
    public int DoubleGapMs { get; set; } = 60;

    /// <summary>长按模式下按住的时间（毫秒）。</summary>
    public int HoldMs { get; set; } = 300;

    /// <summary>连点后停顿模式：每轮点击次数。</summary>
    public int BurstCount { get; set; } = 5;

    /// <summary>连点后停顿模式：每轮结束后的停顿（毫秒）。</summary>
    public int BurstPauseMs { get; set; } = 1000;

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "Data", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
                if (loaded is not null) return loaded;
            }
        }
        catch (Exception ex)
        {
            Log.Write("读取设置失败: " + ex.Message);
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Write("保存设置失败: " + ex.Message);
        }
    }
}

/// <summary>热键下拉框用的候选列表。</summary>
public static class HotkeyCatalog
{
    public sealed record Item(uint Key, string Name)
    {
        // 让 ComboBox 收起时也显示键名，而不是对象类型
        public override string ToString() => Name;
    }

    public static readonly List<Item> ToggleKeys = new()
    {
        new(0x77, "F8"), new(0x71, "F2"), new(0x70, "F1"), new(0x72, "F3"),
        new(0x73, "F4"), new(0x74, "F5"), new(0x75, "F6"), new(0x76, "F7"),
        new(0x78, "F9"), new(0x79, "F10"), new(0x7A, "F11"), new(0x7B, "F12"),
        new(0x13, "Pause"), new(0x2D, "Insert"), new(0x24, "Home"),
    };

    public static readonly List<Item> StopKeys = new()
    {
        new(0x1B, "Esc"), new(0x7B, "F12"), new(0x13, "Pause"), new(0x91, "ScrollLock"),
        new(0x0D, "Enter"),
    };

    private static readonly Dictionary<uint, string> ExtraNames = new()
    {
        [0x08] = "Backspace",
        [0x09] = "Tab",
        [0x0D] = "Enter",
        [0x13] = "Pause",
        [0x14] = "CapsLock",
        [0x1B] = "Esc",
        [0x20] = "Space",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x23] = "End",
        [0x24] = "Home",
        [0x25] = "←",
        [0x26] = "↑",
        [0x27] = "→",
        [0x28] = "↓",
        [0x2C] = "PrintScreen",
        [0x2D] = "Insert",
        [0x2E] = "Delete",
        [0x5B] = "左Win",
        [0x5C] = "右Win",
        [0x5D] = "菜单键",
        [0x6A] = "小键盘*",
        [0x6B] = "小键盘+",
        [0x6D] = "小键盘-",
        [0x6E] = "小键盘.",
        [0x6F] = "小键盘/",
        [0x90] = "NumLock",
        [0x91] = "ScrollLock",
        [0xA0] = "左Shift",
        [0xA1] = "右Shift",
        [0xA2] = "左Ctrl",
        [0xA3] = "右Ctrl",
        [0xA4] = "左Alt",
        [0xA5] = "右Alt",
        [0xBA] = ";",
        [0xBB] = "=",
        [0xBC] = ",",
        [0xBD] = "-",
        [0xBE] = ".",
        [0xBF] = "/",
        [0xC0] = "`",
        [0xDB] = "[",
        [0xDC] = "\\",
        [0xDD] = "]",
        [0xDE] = "'",
    };

    public static string NameOf(uint key)
    {
        var known = ToggleKeys.Concat(StopKeys).FirstOrDefault(x => x.Key == key);
        if (known is not null) return known.Name;

        if (key >= 0x41 && key <= 0x5A) return ((char)key).ToString();          // A–Z
        if (key >= 0x30 && key <= 0x39) return ((char)key).ToString();          // 0–9
        if (key >= 0x70 && key <= 0x87) return $"F{key - 0x6F}";                // F1–F24
        if (key >= 0x60 && key <= 0x69) return $"小键盘{key - 0x60}";           // 小键盘 0–9
        if (ExtraNames.TryGetValue(key, out var name)) return name;

        return $"0x{key:X2}";
    }
}


