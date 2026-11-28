using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Windows.UI;

namespace WinuiClicker;

public sealed partial class MainWindow : Window
{
    private static readonly SolidColorBrush IdleBrush = new(Color.FromArgb(255, 0x88, 0x88, 0x88));
    private static readonly SolidColorBrush RunningBrush = new(Color.FromArgb(255, 0x3F, 0xB9, 0x50));
    private static readonly SolidColorBrush StoppedBrush = new(Color.FromArgb(255, 0xE5, 0x53, 0x4B));

    private readonly ObservableCollection<MacroInfo> _macros = new();
    private readonly List<MacroAction> _editingActions = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<string> _actionDisplay = new();
    private readonly Dictionary<string, MacroAction> _displayMap = new();
    private AppSettings _settings = new();
    private KeyHook? _keyHook;

    private CancellationTokenSource? _clickCts;
    private CancellationTokenSource? _macroCts;
    private long _clickCounter;
    private bool _clickRunning;
    private bool _macroRunning;
    private DispatcherTimer? _statusTimer;
    private bool _settingsReady;
    private uint _lastHotkeyVk;
    private long _lastHotkeyTick;
    private uint? _pendingClickKey;
    private uint? _pendingMacroKey;
    private uint? _pendingStopKey;
    private bool _suppressToggle;
    private bool _suppressOptions;
    private bool _applyingMacroPreset;

    public MainWindow()
    {
        InitializeComponent();
        Title = "轻点";

        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        }
        catch { }
        _settings = AppSettings.Load();
        Localization.SetLanguage(_settings.Language);
        Title = Localization.T("轻点");
        EnsureUniqueHotkeys();

        MacroList.SelectionChanged += (_, _) => OnMacroSelectionChanged();
        ActionsList.SelectionChanged += (_, _) => FillActionEditor();
        ActionsList.ItemsSource = _actionDisplay;
        ActionsList.CanDragItems = true;
        ActionsList.CanReorderItems = true;
        ActionsList.AllowDrop = true;
        ActionsList.DragItemsStarting += (_, args) => { if (args.Items.Count != 1) args.Cancel = true; };
        ActionsList.DragItemsCompleted += (_, _) => OnActionsReordered();
        IntervalBox.ValueChanged += (_, _) =>
        {
            UpdateIntervalHint();
            PersistClickPresetToSelectedMacro();
            UpdateSummary();
        };

        BuildHotkeyMenus();
        ApplySettingsToUi();
        IntervalBox.Value = _settings.LastIntervalMs > 0 ? _settings.LastIntervalMs : _settings.DefaultClickIntervalMs;
        ApplyTheme();
        ApplyAccent(_settings.AccentColor);
        UpdateIntervalHint();
        CountdownBox.ValueChanged += (_, _) => OnQuickSettingChanged();
        DefaultIntervalBox.ValueChanged += (_, _) => OnQuickSettingChanged();
        ClickLimitBox.ValueChanged += (_, _) => OnQuickSettingChanged();
        ClickCountdownSwitch.Toggled += (_, _) => OnQuickSettingChanged();
        _settingsReady = true;
        SaveSettingsButton.IsEnabled = false;

        RestoreWindowBounds();
        InstallCloseHook();
        SetupTray();
        ApplyTopmost(_settings.Topmost);

        // 界面语言：启动时应用（切换后需重启）
        Localization.SetLanguage(_settings.Language);
        Localization.Apply(Content as FrameworkElement);

        // 功能被隔离熔断时，用设置页状态栏提示（不弹窗、不打断操作）
        FaultGuard.AutoDisabled += (feature, error) => DispatcherQueue.TryEnqueue(() =>
        {
            var name = feature switch
            {
                "click" => "连点",
                "macro" => "宏",
                "record" => "录制",
                "tray" => "托盘",
                "import" => "导入",
                "export" => "导出",
                "status" => "状态显示",
                _ => feature,
            };
            SettingsMessage.Text = $"{name} 功能异常，已自动停用（其它功能不受影响）";
            Log.Write($"[隔离] 界面提示: {name} 已停用 - {error}");
        });
        if (_settings.LastTabIndex >= 0 && _settings.LastTabIndex < Tabs.TabItems.Count)
        {
            Tabs.SelectedIndex = _settings.LastTabIndex;
        }
        AutoStartSwitch.IsOn = _settings.AutoStart;
        SoundSwitch.IsOn = _settings.SoundFeedback;
        Tabs.SelectionChanged += (_, _) =>
        {
            // 延后一拍：TabView 切换后会做一次布局，立即滚动会被覆盖
            DispatcherQueue.TryEnqueue(() =>
            {
                try { SettingsScroller.ChangeView(null, 0, null, true); } catch { }
                // 新页签的内容是延迟实例化的，切换后补一次翻译
                Localization.Apply(Content as FrameworkElement);
            });
        };
        if (Content is FrameworkElement rootElement)
        {
            // 首帧渲染后把设置页滚到顶部，避免一进来就停在中间
            rootElement.Loaded += async (_, _) =>
            {
                try { SettingsScroller.ChangeView(null, 0, null, true); } catch { }
                Localization.Apply(rootElement);
                if (!_settings.OnboardingDone) await ShowWelcomeAsync();
            };
        }
        AutoStartSwitch.Toggled += (_, _) =>
        {
            if (_suppressToggle) return;
            ApplyAutoStart(AutoStartSwitch.IsOn);
        };
        MinimizeToTraySwitch.Toggled += (_, _) => OnTrayOptionChanged();
        StartMinimizedSwitch.Toggled += (_, _) => OnTrayOptionChanged();
        TopmostSwitch.Toggled += (_, _) => OnBehaviorToggle();
        AutoHideSwitch.Toggled += (_, _) => OnBehaviorToggle();
        AutoReplaySwitch.Toggled += (_, _) => OnBehaviorToggle();
        LegacyCompatSwitch.Toggled += (_, _) => OnLegacyCompatChanged(null!, null!);
        SoundSwitch.Toggled += (_, _) =>
        {
            if (_suppressToggle) return;
            _settings.SoundFeedback = SoundSwitch.IsOn;
            _settings.Save();
            UpdateSummary();
        };
        LoadMacros();
        StartStatusTimer();
        StartHook();

        Closed += (_, _) =>
        {
            try { _settings.LastTabIndex = Tabs.SelectedIndex; } catch { }
            StopClicks();
            StopMacro();
            _statusTimer?.Stop();
            _keyHook?.Dispose();
            _recordCountdownCts?.Cancel();
            _recorder?.Dispose();
            _tray?.Dispose();
            _tray = null;
            _settings.Save();
        };
    }

    // ================= 设置 =================


    /// <summary>启动时去重：三个热键不允许相同，冲突则回落默认值。</summary>
    private void EnsureUniqueHotkeys()
    {
        var changed = false;

        if (_settings.ClickHotkey == _settings.MacroHotkey)
        {
            _settings.MacroHotkey = 0x78;   // F9
            if (_settings.MacroHotkey == _settings.ClickHotkey) _settings.MacroHotkey = 0x79; // F10
            changed = true;
        }

        if (_settings.EmergencyHotkey == _settings.ClickHotkey || _settings.EmergencyHotkey == _settings.MacroHotkey)
        {
            _settings.EmergencyHotkey = 0x7B; // F12
            changed = true;
        }

        if (changed) _settings.Save();
    }
    private void BuildHotkeyMenus()
    {
        ThemeButton.Flyout = BuildThemeMenu();
    }

    private async void OnCaptureClickHotkey(object sender, RoutedEventArgs e) => await CaptureHotkeyAsync(0);
    private async void OnCaptureMacroHotkey(object sender, RoutedEventArgs e) => await CaptureHotkeyAsync(1);
    private async void OnCaptureEmergencyHotkey(object sender, RoutedEventArgs e) => await CaptureHotkeyAsync(2);

    private async Task CaptureHotkeyAsync(int which)
    {
        var title = which switch { 0 => "连点开关", 1 => "宏开关", _ => "紧急停止" };
        var hint = new TextBlock { Text = "请按下要绑定的键…（Esc 取消）", FontSize = 18 };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = hint,
            CloseButtonText = "取消",
            XamlRoot = Content.XamlRoot,
        };

        uint captured = 0;
        var hook = new KeyHook(Array.Empty<uint>());
        hook.KeyDown += vk =>
        {
            if (vk == 0x1B) { DispatcherQueue.TryEnqueue(() => dialog.Hide()); return; }
            if (vk is 0x10 or 0x11 or 0x12) return;
            captured = vk;
            DispatcherQueue.TryEnqueue(() =>
            {
                hint.Text = $"已捕获：{HotkeyCatalog.NameOf(vk)}";
                dialog.Hide();
            });
        };
        hook.Start();
        try { await dialog.ShowAsync(); }
        finally { hook.Dispose(); }

        if (captured == 0) return;

        // 与「已选择但未保存」的值比对，避免两个功能保存后撞键
        var effClick = _pendingClickKey ?? _settings.ClickHotkey;
        var effMacro = _pendingMacroKey ?? _settings.MacroHotkey;
        var effStop = _pendingStopKey ?? _settings.EmergencyHotkey;
        var otherClick = which != 0 && captured == effClick;
        var otherMacro = which != 1 && captured == effMacro;
        var otherStop = which != 2 && captured == effStop;
        if (otherClick || otherMacro || otherStop)
        {
            SettingsMessage.Text = $"{HotkeyCatalog.NameOf(captured)} 已被其它功能占用";
            return;
        }

        var name = HotkeyCatalog.NameOf(captured);
        if (which == 0) { _pendingClickKey = captured; ClickHotkeyButton.Content = name; }
        else if (which == 1) { _pendingMacroKey = captured; MacroHotkeyButton.Content = name; }
        else { _pendingStopKey = captured; EmergencyHotkeyButton.Content = name; }

        MarkDirty();
        SettingsMessage.Text = $"{title} 已选择 {name}，点「保存设置」生效";
    }
    private MenuFlyout BuildMenu(IEnumerable<HotkeyCatalog.Item> items, Action<uint> onPick)
    {
        var menu = new MenuFlyout();
        foreach (var item in items)
        {
            var key = item.Key;
            var entry = new MenuFlyoutItem { Text = item.Name };
            entry.Click += (_, _) => onPick(key);
            menu.Items.Add(entry);
        }
        return menu;
    }

    private MenuFlyout BuildThemeMenu()
    {
        var menu = new MenuFlyout();
        foreach (var (text, value) in new[] { ("跟随系统", "System"), ("浅色", "Light"), ("深色", "Dark") })
        {
            var entry = new MenuFlyoutItem { Text = text };
            entry.Click += (_, _) =>
            {
                _settings.Theme = value;
                _settings.Save();
                ApplyTheme();
                ThemeButton.Content = text;
                SettingsMessage.Text = Localization.T("主题已切换");
                UpdateSummary();
            };
            menu.Items.Add(entry);
        }
        return menu;
    }

    private void ApplySettingsToUi()
    {
        // 程序化赋值不应被当成"用户改动"，否则保存/导入后会误亮保存按钮
        var wasReady = _settingsReady;
        _settingsReady = false;
        try
        {
            ClickHotkeyButton.Content = HotkeyCatalog.NameOf(_settings.ClickHotkey);
            MacroHotkeyButton.Content = HotkeyCatalog.NameOf(_settings.MacroHotkey);
            EmergencyHotkeyButton.Content = HotkeyCatalog.NameOf(_settings.EmergencyHotkey);
            ThemeButton.Content = _settings.Theme switch { "Light" => "浅色", "Dark" => "深色", _ => "跟随系统" };
            ClickCountdownSwitch.IsOn = _settings.ClickCountdown;
            CountdownBox.Value = _settings.MacroCountdownSeconds;
            DefaultIntervalBox.Value = _settings.DefaultClickIntervalMs;
            ClickLimitBox.Value = _settings.ClickLimit;

            _suppressToggle = true;
            AutoStartSwitch.IsOn = _settings.AutoStart;
            SoundSwitch.IsOn = _settings.SoundFeedback;
            MinimizeToTraySwitch.IsOn = _settings.MinimizeToTray;
            StartMinimizedSwitch.IsOn = _settings.StartMinimized;
            TopmostSwitch.IsOn = _settings.Topmost;
            AutoHideSwitch.IsOn = _settings.AutoHideOnRun;
            AutoReplaySwitch.IsOn = _settings.AutoReplayAfterRecording;
            BeepKindBox.SelectedIndex = _settings.BeepKind switch { 0x30 => 1, 0x10 => 2, _ => 0 };
            LanguageBox.SelectedIndex = string.Equals(_settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            LegacyCompatSwitch.IsOn = _settings.LegacyClickCompat;
            Native.LegacyClickMode = _settings.LegacyClickCompat;

            var elevated = IsElevated();
            RelaunchButton.IsEnabled = !elevated;
            RelaunchButton.Content = elevated ? "已是管理员权限" : "以管理员身份重启";
            PermissionHint.Text = elevated
                ? "当前：管理员权限 · 可以操作以管理员运行的程序"
                : "当前：标准权限 · 管理员运行的程序（如任务管理器）无法被模拟操作";

            _suppressToggle = false;
            UpdateSummary();

            ToggleButton.Content = Localization.F("开始连点（{0}）", HotkeyCatalog.NameOf(_settings.ClickHotkey));
            MacroToggleButton.Content = Localization.F("开始宏（{0}）", HotkeyCatalog.NameOf(_settings.MacroHotkey));
            UpdateClickLimitHint();
            ApplyRecorderOptionsUi();
        }
        finally
        {
            _settingsReady = wasReady;
            _suppressToggle = false;
        }
    }

    private void UpdateClickLimitHint()
    {
        var limit = _settings.ClickLimit;
        ClickLimitHint.Text = limit > 0
            ? Localization.F("次数上限：{0} 次，到达后自动停止（可在「设置」里修改）", limit)
            : Localization.T("次数上限：无限（可在「设置」里设置上限）");
    }

    private void ApplyTheme()
    {
        if (Content is not FrameworkElement root) return;
        var target = _settings.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        // 先回到 Default 再设目标值，强制重新解析主题资源
        root.RequestedTheme = ElementTheme.Default;
        root.RequestedTheme = target;
    }


    /// <summary>把强调色覆盖到系统 Accent 资源，让选中态、开关、焦点框等一并跟随。</summary>
    private void ApplyAccent(string hex)
    {
        var color = ParseHex(hex);
        var resources = Application.Current.Resources;

        if (resources.TryGetValue("AppAccentBrush", out var custom) && custom is SolidColorBrush customBrush)
        {
            customBrush.Color = color;
        }

        try { resources["SystemAccentColor"] = color; } catch { }
        resources["SystemAccentColorLight1"] = Lighten(color, 0.15);
        resources["SystemAccentColorLight2"] = Lighten(color, 0.30);
        resources["SystemAccentColorLight3"] = Lighten(color, 0.45);
        resources["SystemAccentColorDark1"] = Darken(color, 0.15);
        resources["SystemAccentColorDark2"] = Darken(color, 0.30);
        resources["SystemAccentColorDark3"] = Darken(color, 0.45);

        var brushNames = new[]
        {
            "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
            "SystemControlHighlightAccentBrush", "SystemControlBackgroundAccentBrush",
            "SystemControlForegroundAccentBrush", "SystemControlHighlightListAccentLowBrush",
            "SystemControlHighlightListAccentMediumBrush",
        };
        foreach (var name in brushNames)
        {
            if (resources.TryGetValue(name, out var existingBrush) && existingBrush is SolidColorBrush currentBrush)
            {
                currentBrush.Color = color;   // 原地改色，已加载控件会重绘
            }
            else
            {
                try { resources[name] = new SolidColorBrush(color); } catch { }
            }
        }

        // 强调色浅染：胶囊背景 + 顶部渐变
        if (resources.TryGetValue("AccentTintBrush", out var tintValue) && tintValue is SolidColorBrush tint)
        {
            tint.Color = Color.FromArgb(0x18, color.R, color.G, color.B);
        }

        UpdateSummary();

        if (resources.TryGetValue("HeroGradientBrush", out var heroValue) && heroValue is LinearGradientBrush hero &&
            hero.GradientStops.Count >= 3)
        {
            hero.GradientStops[0].Color = Color.FromArgb(0x16, color.R, color.G, color.B);
            hero.GradientStops[1].Color = Color.FromArgb(0x08, color.R, color.G, color.B);
            hero.GradientStops[2].Color = Color.FromArgb(0x00, color.R, color.G, color.B);
        }
    }

    private static Color Lighten(Color color, double amount)
    {
        byte Mix(byte value) => (byte)Math.Clamp(value + (255 - value) * amount, 0, 255);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }

    private static Color Darken(Color color, double amount)
    {
        byte Mix(byte value) => (byte)Math.Clamp(value * (1 - amount), 0, 255);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }


    /// <summary>Windows 式自定义颜色：对话框里选，确认后生效。</summary>
    private async void OnCustomColor(object sender, RoutedEventArgs e)
    {
        var picker = new ColorPicker
        {
            Color = ParseHex(_settings.AccentColor),
            IsAlphaEnabled = false,
            IsHexInputVisible = true,
            IsColorChannelTextInputVisible = true,
            IsColorSliderVisible = true,
            IsColorSpectrumVisible = true,
            MinWidth = 320,
        };
        var dialog = new ContentDialog
        {
            Title = "更改强调色",
            Content = picker,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var c = picker.Color;
        var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        _settings.AccentColor = hex;
        ApplyAccent(hex);
        _settings.Save();
        SettingsMessage.Text = "强调色已应用";
    }
    private static Color ParseHex(string hex)
    {
        var value = (hex ?? string.Empty).TrimStart('#');
        if (value.Length == 6 &&
            byte.TryParse(value.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(value.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(value.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return Color.FromArgb(255, 0x0F, 0x6C, 0xBD);
    }

    private void OnAccentClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string hex) return;
        _settings.AccentColor = hex;
        ApplyAccent(hex);
        _settings.Save();
        SettingsMessage.Text = "强调色已应用";
    }

    /// <summary>数值类改动只标记未保存，点「保存设置」后生效。</summary>
    private void OnQuickSettingChanged()
    {
        if (!_settingsReady) return;
        MarkDirty();
    }

    private void MarkDirty()
    {
        SaveSettingsButton.IsEnabled = true;
        SettingsMessage.Text = Localization.T("有未保存的改动");
    }
    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        if (_pendingClickKey is uint ck) _settings.ClickHotkey = ck;
        if (_pendingMacroKey is uint mk) _settings.MacroHotkey = mk;
        if (_pendingStopKey is uint sk) _settings.EmergencyHotkey = sk;

        _settings.MacroCountdownSeconds = (int)Math.Max(0, CountdownBox.Value);
        _settings.ClickCountdown = ClickCountdownSwitch.IsOn;
        _settings.DefaultClickIntervalMs = (int)Math.Max(1, DefaultIntervalBox.Value);
        _settings.ClickLimit = (int)Math.Max(0, ClickLimitBox.Value);

        _settings.Save();

        StopClicks();
        StopMacro();
        _keyHook?.Dispose();
        _keyHook = null;
        StartHook();
        ApplyTheme();
        ApplySettingsToUi();
        _pendingClickKey = _pendingMacroKey = _pendingStopKey = null;
        SaveSettingsButton.IsEnabled = false;
        SettingsMessage.Text = Localization.T("已保存并生效");
    }

    // ================= 热键 =================

    private void StartHook()
    {
        var keys = new[] { _settings.ClickHotkey, _settings.MacroHotkey, _settings.EmergencyHotkey };

        if (_keyHook is null)
        {
            _keyHook = new KeyHook(keys);
            _keyHook.KeyDown += OnGlobalKeyDown;
            _keyHook.Start();
        }
        else
        {
            _keyHook.UpdateKeys(keys);
        }

        ChipClick.Text = $"{HotkeyCatalog.NameOf(_settings.ClickHotkey)}  {Localization.T("连点")}";
        ChipMacro.Text = $"{HotkeyCatalog.NameOf(_settings.MacroHotkey)}  {Localization.T("宏")}";
        ChipStop.Text = $"{HotkeyCatalog.NameOf(_settings.EmergencyHotkey)}  {Localization.T("紧急停止")}";
    }
    private void OnGlobalKeyDown(uint virtualKey)
    {
        // 去抖：按住热键会触发系统按键重复，300ms 内同键只处理一次
        var now = Environment.TickCount64;
        if (virtualKey == _lastHotkeyVk && now - _lastHotkeyTick < 300) return;
        _lastHotkeyVk = virtualKey;
        _lastHotkeyTick = now;

        Log.Write($"OnGlobalKeyDown vk=0x{virtualKey:X2}");
        DispatcherQueue.TryEnqueue(() =>
        {
            // 每个功能单独隔离：一个功能异常不会带走其它功能
            if (virtualKey == _settings.EmergencyHotkey) FaultGuard.Run("stop", EmergencyStop);
            else if (virtualKey == _settings.ClickHotkey) FaultGuard.Run("click", ToggleClick);
            else if (virtualKey == _settings.MacroHotkey) FaultGuard.Run("macro", ToggleMacro);
        });
    }


    private void OnStopAll(object sender, RoutedEventArgs e) => EmergencyStop();

    private void EmergencyStop()
    {
        Log.Write("EmergencyStop");
        Native.ClicksBlocked = true;
        Native.MacroBlocked = true;
        _recordCountdownCts?.Cancel();
        if (_recorder is { IsRecording: true }) StopRecordingAndSave();
        StopClicks();
        StopMacro();
        ClickDot.Fill = StoppedBrush;
        MacroDot.Fill = StoppedBrush;
        ClickStatus.Text = Localization.T("已紧急停止");
        MacroStatusText.Text = Localization.T("已紧急停止");
    }

    private void StartStatusTimer()
    {
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _statusTimer.Tick += (_, _) => FaultGuard.Run("status", () =>
        {
            if (_clickRunning) ClickStatus.Text = Localization.F("运行中 · {0} · 已点击 {1} 次", ModeLabel(_settings.ClickMode), Interlocked.Read(ref _clickCounter));
        });
        _statusTimer.Start();
    }

    // ================= 连点 =================

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string tag) return;
        if (!int.TryParse(tag, out var perSecond) || perSecond <= 0) return;
        IntervalBox.Value = Math.Max(1, Math.Round(1000d / perSecond));
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        FaultGuard.Reset("click");   // 用户主动点按钮时允许重试
        ToggleClick();
    }

    private MouseButton SelectedButton()
    {
        if (MiddleRadio.IsChecked == true) return MouseButton.Middle;
        if (RightRadio.IsChecked == true) return MouseButton.Right;
        return MouseButton.Left;
    }

    private void ToggleClick()
    {
        if (_clickRunning)
        {
            StopClicks();
            return;
        }

        var interval = (int)Math.Max(1, Math.Round(IntervalBox.Value));
        var button = SelectedButton();
        var limit = _settings.ClickLimit;
        var countdown = _settings.ClickCountdown ? Math.Max(0, _settings.MacroCountdownSeconds) : 0;
        var jitterMs = Math.Max(0, _settings.ClickJitterMs);
        var jitterPx = Math.Max(0, _settings.ClickJitterPx);
        var random = new Random();
        // 抖动围绕「开始时的光标位置」，避免每次基于上一次偏移导致累积漂移
        var basePoint = jitterPx > 0 ? Native.GetCursorPosition() : default;

        var mode = _settings.ClickMode;
        var doubleGap = Math.Clamp(_settings.DoubleGapMs, 10, 1000);
        var holdMs = Math.Clamp(_settings.HoldMs, 20, 5000);
        var burstCount = Math.Clamp(_settings.BurstCount, 1, 50);
        var burstPause = Math.Clamp(_settings.BurstPauseMs, 50, 60000);

        // 记住这次的间隔，重启后恢复
        _settings.LastIntervalMs = interval;
        _settings.Save();
        SetModeControlsEnabled(false);

        var token = new CancellationTokenSource();
        _clickCts = token;
        _clickRunning = true;
        Native.ClicksBlocked = false;   // 开始前解除熔断
        _clickCounter = 0;
        ToggleButton.Content = $"停止连点（{HotkeyCatalog.NameOf(_settings.ClickHotkey)}）";
        ClickDot.Fill = RunningBrush;
        Beep(true);

        Task.Run(() =>
        {
            for (var i = countdown; i > 0; i--)
            {
                if (token.IsCancellationRequested) return;
                var seconds = i;
                DispatcherQueue.TryEnqueue(() => ClickStatus.Text = Localization.F("{0} 秒后开始…", seconds));
                Thread.Sleep(1000);
            }

            DispatcherQueue.TryEnqueue(() => ClickStatus.Text = Localization.F("运行中…（{0}）", ModeLabel(mode)));
            try
            {
                bool ClickOnce(MouseButton target)
                {
                    if (Native.ClicksBlocked) return false;
                    if (jitterPx > 0)
                    {
                        Native.ClickAt(
                            basePoint.X + random.Next(-jitterPx, jitterPx + 1),
                            basePoint.Y + random.Next(-jitterPx, jitterPx + 1),
                            target);
                    }
                    else
                    {
                        Native.Click(target);
                    }

                    var count = Interlocked.Increment(ref _clickCounter);
                    if (limit > 0 && count >= limit)
                    {
                        DispatcherQueue.TryEnqueue(() => FaultGuard.Run("click", StopClicks));
                        return false;   // 立即结束本周期，避免多拍出上限
                    }

                    return true;
                }

                // 分段等待，随时响应停止/熔断
                bool Wait(int milliseconds)
                {
                    var left = milliseconds;
                    while (left > 0)
                    {
                        if (token.IsCancellationRequested || Native.ClicksBlocked) return false;
                        var slice = Math.Min(20, left);
                        Thread.Sleep(slice);
                        left -= slice;
                    }
                    return true;
                }

                var alternateRight = false;

                Native.RunLoop(
                    () =>
                    {
                        switch (mode)
                        {
                            case "Double":
                                if (!ClickOnce(button)) return;
                                if (!Wait(doubleGap)) return;
                                ClickOnce(button);
                                break;

                            case "Hold":
                                if (jitterPx > 0)
                                {
                                    Native.MoveTo(
                                        basePoint.X + random.Next(-jitterPx, jitterPx + 1),
                                        basePoint.Y + random.Next(-jitterPx, jitterPx + 1));
                                }

                                Native.MouseDown(button);
                                try
                                {
                                    // 长按也算一次点击，否则次数上限永远触发不了
                                    var holdCount = Interlocked.Increment(ref _clickCounter);
                                    var reached = limit > 0 && holdCount >= limit;
                                    if (reached) DispatcherQueue.TryEnqueue(() => FaultGuard.Run("click", StopClicks));
                                    else Wait(holdMs);
                                }
                                finally
                                {
                                    Native.MouseUp(button);
                                }
                                break;

                            case "Alternate":
                                alternateRight = !alternateRight;
                                ClickOnce(alternateRight ? MouseButton.Right : MouseButton.Left);
                                break;

                            case "Burst":
                                for (var i = 0; i < burstCount; i++)
                                {
                                    if (!ClickOnce(button)) return;
                                    if (i < burstCount - 1 && !Wait(interval)) return;
                                }
                                break;

                            default:
                                ClickOnce(button);
                                break;
                        }
                    },
                    () => mode == "Burst"
                        ? burstPause
                        : (jitterMs > 0 ? Math.Max(1, interval + random.Next(-jitterMs, jitterMs + 1)) : interval),
                    token.Token);
            }
            catch (Exception ex)
            {
                Log.Write("连点线程异常: " + ex.Message);
            }
            finally
            {
                DispatcherQueue.TryEnqueue(() => FaultGuard.Run("click", StopClicks));
            }
        });

        ClickStatus.Text = countdown > 0
            ? Localization.F("{0} 秒后开始…（{1}）", countdown, ModeLabel(mode))
            : Localization.F("运行中…（{0}）", ModeLabel(mode));
        RefreshTrayState();

        if (_settings.AutoHideOnRun) HideToTray();
    }

    private void StopClicks()
    {
        if (!_clickRunning) return;
        Log.Write($"StopClicks 共 {Interlocked.Read(ref _clickCounter)} 次");
        _clickRunning = false;
        Native.ClicksBlocked = true;    // 立即熔断，残留线程注入不出去
        Native.ReleaseAllButtons();     // 长按模式被中断时保证按键松开
        SetModeControlsEnabled(true);
        _clickCts?.Cancel();
        _clickCts?.Dispose();
        _clickCts = null;
        ToggleButton.Content = Localization.F("开始连点（{0}）", HotkeyCatalog.NameOf(_settings.ClickHotkey));
        ClickStatus.Text = Localization.F("已停止 · 共点击 {0} 次", Interlocked.Read(ref _clickCounter));
        Beep(false);
        ClickDot.Fill = IdleBrush;
        RefreshTrayState();
    }

    // ================= 宏 =================

    private void OnRefreshMacros(object sender, RoutedEventArgs e) => LoadMacros();

    private static ListViewItem? FindListViewItem(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ListViewItem item) return item;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void OnMacroListRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var item = FindListViewItem(e.OriginalSource as DependencyObject);
        if (item is not null) MacroList.SelectedIndex = MacroList.IndexFromContainer(item);
    }

    private void OnActionsListRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var item = FindListViewItem(e.OriginalSource as DependencyObject);
        if (item is not null) ActionsList.SelectedIndex = ActionsList.IndexFromContainer(item);
    }
    private void OnMacroToggle(object sender, RoutedEventArgs e)
    {
        FaultGuard.Reset("macro");
        ToggleMacro();
    }

    private void OnMacroListDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e) => ToggleMacro();

    private void ToggleMacro()
    {
        if (_macroRunning)
        {
            StopMacro();
            return;
        }

        if (MacroList.SelectedItem is not MacroInfo macro)
        {
            MacroStatusText.Text = Localization.T("请先在左侧选中一个宏");
            MacroDot.Fill = StoppedBrush;
            return;
        }

        var token = new CancellationTokenSource();
        _macroCts = token;
        _macroRunning = true;
        Native.MacroBlocked = false;    // 开始前解除熔断
        MacroToggleButton.Content = "停止宏";
        MacroDot.Fill = RunningBrush;

        var all = _macros.ToList();
        var runner = new MacroRunner();
        runner.Status += message => DispatcherQueue.TryEnqueue(() => MacroDetailText.Text = message);
        runner.CounterChanged += count => DispatcherQueue.TryEnqueue(() => MacroStatusText.Text = Localization.F("运行中 · 已执行 {0} 次", count));
        var countdown = Math.Max(0, _settings.MacroCountdownSeconds);

        Task.Run(() =>
        {
            for (var i = countdown; i > 0; i--)
            {
                if (token.IsCancellationRequested) return;
                var seconds = i;
                DispatcherQueue.TryEnqueue(() => MacroStatusText.Text = Localization.F("{0} 秒后开始：{1}", seconds, macro.Name));
                Thread.Sleep(1000);
            }

            if (token.IsCancellationRequested) return;

            MacroRunResult result;
            try
            {
                result = runner.Run(macro, all, token.Token);
            }
            catch (Exception ex)
            {
                Log.Write("宏执行异常: " + ex);
                result = MacroRunResult.Failed;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                _macroRunning = false;
                MacroToggleButton.Content = Localization.F("开始宏（{0}）", HotkeyCatalog.NameOf(_settings.MacroHotkey));
                MacroDot.Fill = result == MacroRunResult.Completed ? IdleBrush : StoppedBrush;
                MacroStatusText.Text = result switch
                {
                    MacroRunResult.Completed => Localization.T("执行完成"),
                    MacroRunResult.Stopped => Localization.T("已停止"),
                    _ => Localization.T("执行失败（见日志）"),
                };
            });
        });

        MacroStatusText.Text = countdown > 0 ? Localization.F("{0} 秒后开始：{1}", countdown, macro.Name) : Localization.F("运行中：{0}", macro.Name);
        RefreshTrayState();

        if (_settings.AutoHideOnRun) HideToTray();
    }

    private void StopMacro()
    {
        if (!_macroRunning) return;
        _macroRunning = false;
        Native.MacroBlocked = true;     // 立即熔断
        _macroCts?.Cancel();
        _macroCts?.Dispose();
        _macroCts = null;
        MacroToggleButton.Content = Localization.F("开始宏（{0}）", HotkeyCatalog.NameOf(_settings.MacroHotkey));
        MacroStatusText.Text = "已停止";
        MacroDot.Fill = IdleBrush;
        RefreshTrayState();
    }

    private void LoadMacros()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Data");
        _macros.Clear();
        foreach (var macro in MacroStore.Load(directory)) _macros.Add(macro);

        // 优先恢复上次选中的宏，避免默认选中第一项导致误跑
        var remembered = _macros.FirstOrDefault(m => m.Name == _settings.LastMacroName);
        if (remembered is not null) MacroList.SelectedItem = remembered;

        ApplyMacroFilter();
    }

    private void OnMacroSearchChanged(object sender, TextChangedEventArgs e) => ApplyMacroFilter();

    private void ApplyMacroFilter()
    {
        if (MacroList is null || MacroSearchBox is null) return;

        var query = MacroSearchBox.Text?.Trim() ?? string.Empty;
        var previous = MacroList.SelectedItem as MacroInfo;

        var view = string.IsNullOrEmpty(query)
            ? _macros.ToList()
            : _macros.Where(m => m.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();

        MacroList.ItemsSource = view;

        if (previous is not null && view.Contains(previous)) MacroList.SelectedItem = previous;
        else if (view.Count > 0) MacroList.SelectedItem = view[0];

        OnMacroSelectionChanged();
    }

    private void OnMacroSelectionChanged()
    {
        if (LoopEnabledSwitch is null) return;

        _editingActions.Clear();
        if (MacroList.SelectedItem is MacroInfo macro)
        {
            _editingActions.AddRange(macro.Actions.OrderBy(a => a.Order));
            MacroTitle.Text = macro.Name;
            MacroDetailText.Text = macro.Detail;
            LoopEnabledSwitch.IsOn = macro.LoopEnabled;
            LoopCountBox.Value = macro.LoopCount;
            LoopIntervalBox.Value = macro.IntervalMs;
            _settings.LastMacroName = macro.Name;
            MacroClickPresetText.Text = macro.ClickPresetText;
            ApplyMacroClickPreset(macro);
        }
        else
        {
            MacroTitle.Text = "未选中宏";
            MacroClickPresetText.Text = string.Empty;
            MacroDetailText.Text = _macros.Count == 0
                ? "没有找到宏文件。把宏 JSON 放进程序目录的 Data 文件夹即可。"
                : "未选中宏。";
        }

        RefreshActions();
        UpdateMacroButtons();
    }

    /// <summary>没有选中宏时，脚本/保存/动作按钮直接禁用，避免点了没反应。</summary>
    private void UpdateMacroButtons()
    {
        var hasMacro = MacroList?.SelectedItem is MacroInfo;

        if (ScriptButton is not null) ScriptButton.IsEnabled = hasMacro;
        if (SaveMacroButton is not null) SaveMacroButton.IsEnabled = hasMacro;
        if (AddActionButton is not null) AddActionButton.IsEnabled = hasMacro;
        if (RemoveActionButton is not null) RemoveActionButton.IsEnabled = hasMacro && ActionsList?.SelectedIndex >= 0;
    }

    private void RefreshActions()
    {
        _displayMap.Clear();
        _actionDisplay.Clear();
        for (var i = 0; i < _editingActions.Count; i++)
        {
            var text = $"{i + 1}.  {_editingActions[i].Describe()}";
            _actionDisplay.Add(text);
            _displayMap[text] = _editingActions[i];
        }
    }

    /// <summary>拖拽结束：按列表新顺序重排动作。</summary>
    private void OnActionsReordered()
    {
        if (_actionDisplay.Count != _editingActions.Count) return;

        var ordered = new List<MacroAction>();
        foreach (var text in _actionDisplay)
        {
            if (_displayMap.TryGetValue(text, out var action)) ordered.Add(action);
        }
        if (ordered.Count != _editingActions.Count) return;

        _editingActions.Clear();
        _editingActions.AddRange(ordered);
        for (var i = 0; i < _editingActions.Count; i++) _editingActions[i].Order = i;

        RefreshActions();
        MacroMessage.Text = "顺序已调整（记得保存）";
    }

    // ================= 动作编辑 =================

    private void FillActionEditor()
    {
        var index = ActionsList.SelectedIndex;

        if (RemoveActionButton is not null)
            RemoveActionButton.IsEnabled = index >= 0 && MacroList.SelectedItem is MacroInfo;

        if (index < 0 || index >= _editingActions.Count) return;

        var action = _editingActions[index];
        ActTypeBox.SelectedIndex = action.Kind switch
        {
            MacroActionKind.MouseClick => 0,
            MacroActionKind.Wait => 1,
            MacroActionKind.KeyPress => 2,
            MacroActionKind.MouseScroll => 3,
            MacroActionKind.FindColor => 4,
            MacroActionKind.FindImage => 5,
            MacroActionKind.ExecuteMacro => 6,
            _ => -1,   // 脚本控制语句（if/while/set…）请在脚本编辑器中修改
        };
        ActXBox.Value = action.X;
        ActYBox.Value = action.Y;
        ActWaitBox.Value = action.WaitSeconds;
        ActVkBox.Value = action.VirtualKey;
        ActModBox.SelectedIndex = (int)action.Modifiers switch { 2 => 1, 1 => 2, 4 => 3, 3 => 4, 6 => 5, _ => 0 };
        ActOpBox.SelectedIndex = action.Operation switch { "RightClick" => 1, "MiddleClick" => 2, "MoveTo" => 3, _ => 0 };
        ActToleranceBox.Value = action.Tolerance;
        ActImageBox.Text = action.ImagePath;
        ActTargetBox.Text = string.IsNullOrEmpty(action.TargetMacroName) ? action.TargetMacroId : action.TargetMacroName;
        ActNotFoundBox.SelectedIndex = (int)action.NotFound;
        UpdatePanels();
    }

    private void OnActionTypeChanged(object sender, SelectionChangedEventArgs e) => UpdatePanels();

    private void UpdatePanels()
    {
        if (PanelClick is null) return;
        var index = ActTypeBox.SelectedIndex;
        PanelClick.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelWait.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelKey.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelColor.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;
        PanelImage.Visibility = index == 5 ? Visibility.Visible : Visibility.Collapsed;
        PanelCall.Visibility = index == 6 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void OnApplyAction(object sender, RoutedEventArgs e)
    {
        var index = ActionsList.SelectedIndex;
        if (index < 0 || index >= _editingActions.Count)
        {
            MacroMessage.Text = "先选中一个动作";
            return;
        }

        if (ActTypeBox.SelectedIndex < 0)
        {
            MacroMessage.Text = "脚本控制语句请在「脚本…」编辑器中修改";
            return;
        }

        var action = _editingActions[index];
        action.Kind = ActTypeBox.SelectedIndex switch
        {
            1 => MacroActionKind.Wait,
            2 => MacroActionKind.KeyPress,
            3 => MacroActionKind.MouseScroll,
            4 => MacroActionKind.FindColor,
            5 => MacroActionKind.FindImage,
            6 => MacroActionKind.ExecuteMacro,
            _ => MacroActionKind.MouseClick,
        };
        action.X = (int)ActXBox.Value;
        action.Y = (int)ActYBox.Value;
        action.WaitSeconds = ActWaitBox.Value;
        action.VirtualKey = (uint)Math.Max(0, ActVkBox.Value);
        action.Modifiers = ActModBox.SelectedIndex switch { 1 => 2u, 2 => 1u, 3 => 4u, 4 => 3u, 5 => 6u, _ => 0u };
        action.Operation = ActOpBox.SelectedIndex switch { 1 => "RightClick", 2 => "MiddleClick", 3 => "MoveTo", _ => "Click" };
        action.PositionMode = "Absolute";
        action.Tolerance = (int)ActToleranceBox.Value;
        action.ImagePath = ActImageBox.Text?.Trim() ?? string.Empty;
        action.TargetMacroName = ActTargetBox.Text?.Trim() ?? string.Empty;
        action.NotFound = (NotFoundBehavior)Math.Clamp(ActNotFoundBox.SelectedIndex, 0, 2);

        RefreshActions();
        ActionsList.SelectedIndex = index;
        MacroMessage.Text = "已应用到动作（记得保存）";
    }

    private void OnAddAction(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not MacroInfo) return;
        _editingActions.Add(new MacroAction { Kind = MacroActionKind.MouseClick, Operation = "Click", Order = _editingActions.Count });
        RefreshActions();
        ActionsList.SelectedIndex = _editingActions.Count - 1;
        MacroMessage.Text = "已添加动作（记得保存）";
    }

    private async void OnOpenScript(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not MacroInfo macro)
        {
            MacroMessage.Text = "请先在左侧选中一个宏";
            return;
        }

        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Height = 320,
            Text = ScriptParser.Export(_editingActions),
        };

        var replace = new CheckBox { Content = "替换现有动作（不勾选则追加到末尾）", IsChecked = true };
        var error = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
        };
        var help = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            Text = "脚本 v2：wait 0.5 ｜ click [x y] left/right/middle ｜ move x y ｜ key ctrl+shift+s ｜ scroll up 3\n" +
                   "变量：set x = 1 + 2 ｜ 条件：if x > 3 … elif … else … end ｜ 循环：while x < 10 … end ｜ loop 5 … end ｜ for i = 1 to 10 … end\n" +
                   "函数：random(a,b) abs min max round floor ceil sqrt pow len upper lower contains str num ｜ 变量：mouse_x mouse_y screen_w screen_h count\n" +
                   "控制：break / continue ｜ 日志：log \"文本\" ｜ # 或 // 开头是注释",
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(help);
        panel.Children.Add(box);
        panel.Children.Add(replace);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            Title = $"脚本编辑 · {macro.Name}",
            Content = panel,
            PrimaryButtonText = "应用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            var result = ScriptParser.Parse(box.Text ?? string.Empty);
            if (!result.Ok)
            {
                error.Text = string.Join(Environment.NewLine, result.Errors.Take(8));
                args.Cancel = true;   // 有错就不关窗，方便继续改
                return;
            }

            if (result.Actions.Count == 0)
            {
                error.Text = "脚本里没有可执行动作";
                args.Cancel = true;
                return;
            }

            var append = replace.IsChecked != true;
            if (!append) _editingActions.Clear();
            _editingActions.AddRange(result.Actions);
            for (var i = 0; i < _editingActions.Count; i++) _editingActions[i].Order = i;

            RefreshActions();
            MacroMessage.Text = $"脚本已应用（{(append ? "追加" : "替换")} {result.Actions.Count} 个动作，记得保存宏）";
        };

        await dialog.ShowAsync();
    }

    private void OnRemoveAction(object sender, RoutedEventArgs e)
    {
        var index = ActionsList.SelectedIndex;
        if (index < 0 || index >= _editingActions.Count) return;
        _editingActions.RemoveAt(index);
        for (var i = 0; i < _editingActions.Count; i++) _editingActions[i].Order = i;
        RefreshActions();
        MacroMessage.Text = "已删除动作（记得保存）";
    }

    private void OnMoveUp(object sender, RoutedEventArgs e) => MoveAction(-1);

    private void OnMoveDown(object sender, RoutedEventArgs e) => MoveAction(1);

    private void MoveAction(int delta)
    {
        var index = ActionsList.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _editingActions.Count) return;
        (_editingActions[index], _editingActions[target]) = (_editingActions[target], _editingActions[index]);
        for (var i = 0; i < _editingActions.Count; i++) _editingActions[i].Order = i;
        RefreshActions();
        ActionsList.SelectedIndex = target;
        MacroMessage.Text = "已调整顺序（记得保存）";
    }

    private async void OnPickCoordinate(object sender, RoutedEventArgs e)
    {
        for (var i = 3; i > 0; i--)
        {
            MacroMessage.Text = $"{i} 秒后记录光标位置…";
            await Task.Delay(1000);
        }

        var point = Native.GetCursorPosition();
        ActXBox.Value = point.X;
        ActYBox.Value = point.Y;
        MacroMessage.Text = $"已记录：{point.X}, {point.Y}（记得应用 + 保存）";
    }

    private async void OnSaveMacro(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not MacroInfo macro) return;

        try
        {
            var structureError = ScriptRuntime.Validate(_editingActions);
            if (structureError is not null)
            {
                MacroMessage.Text = "脚本结构错误：" + structureError;
                return;
            }

            var node = JsonNode.Parse(await File.ReadAllTextAsync(macro.FilePath)) ?? new JsonObject();
            node["Name"] = macro.Name;

            var loopEnabled = LoopEnabledSwitch.IsOn;
            var loopCount = (int)Math.Max(0, LoopCountBox.Value);
            var loopInterval = (int)Math.Max(0, LoopIntervalBox.Value);
            node["LoopEnabled"] = loopEnabled;
            node["LoopCount"] = loopCount;
            node["LoopIntervalMs"] = loopInterval;

            // 连点配置以内存中的宏为准，避免被文件里的旧值覆盖
            node["ClickMode"] = macro.ClickMode;
            node["ClickIntervalMs"] = macro.ClickIntervalMs;
            node["ClickDoubleGapMs"] = macro.ClickDoubleGapMs;
            node["ClickHoldMs"] = macro.ClickHoldMs;
            node["ClickBurstCount"] = macro.ClickBurstCount;
            node["ClickBurstPauseMs"] = macro.ClickBurstPauseMs;
            node["ClickJitterMs"] = macro.ClickJitterMs;
            node["ClickJitterPx"] = macro.ClickJitterPx;
            macro.LoopEnabled = loopEnabled;
            macro.LoopCount = loopCount;
            macro.IntervalMs = Math.Max(1, loopInterval);

            var actions = new JsonArray();
            for (var i = 0; i < _editingActions.Count; i++)
            {
                _editingActions[i].Order = i;
                actions.Add(ToJson(_editingActions[i]));
            }

            node["Actions"] = actions;
            await File.WriteAllTextAsync(macro.FilePath, node.ToJsonString(new() { WriteIndented = true }));

            macro.Actions = _editingActions.ToList();
            MacroMessage.Text = "已保存";
            RefreshActions();
        }
        catch (Exception ex)
        {
            MacroMessage.Text = "保存失败：" + ex.Message;
            Log.Write("保存宏失败: " + ex);
        }
    }

    private static JsonObject ToJson(MacroAction action)
    {
        // 以原始 JSON 为底，保留未建模字段（Hotkey/Note/自定义项等）
        var obj = action.Source?.DeepClone() as JsonObject ?? new JsonObject();
        obj["Order"] = action.Order;
        obj["Type"] = action.Kind.ToString();

        switch (action.Kind)
        {
            case MacroActionKind.MouseClick:
                obj["X"] = action.X;
                obj["Y"] = action.Y;
                obj["Operation"] = action.Operation;
                obj["PositionMode"] = action.PositionMode;
                break;
            case MacroActionKind.Wait:
                obj["WaitSeconds"] = action.WaitSeconds;
                break;
            case MacroActionKind.KeyPress:
                obj["VirtualKey"] = action.VirtualKey;
                obj["Modifiers"] = action.Modifiers;
                break;
            case MacroActionKind.MouseScroll:
                obj["Direction"] = action.Direction;
                obj["Notches"] = action.Notches;
                break;
            case MacroActionKind.FindColor:
                obj["TargetColor"] = action.TargetColor;
                obj["Tolerance"] = action.Tolerance;
                obj["Operation"] = action.Operation;
                obj["NotFoundBehavior"] = action.NotFound.ToString();
                break;
            case MacroActionKind.FindImage:
                obj["ImagePath"] = action.ImagePath;
                obj["MatchThreshold"] = action.MatchThreshold;
                obj["Operation"] = action.Operation;
                obj["NotFoundBehavior"] = action.NotFound.ToString();
                break;
            case MacroActionKind.ExecuteMacro:
                obj["TargetMacroName"] = action.TargetMacroName;
                obj["Mode"] = action.TransferMode;
                break;

            // 脚本语言 v2
            case MacroActionKind.SetVariable:
                obj["VarName"] = action.VarName;
                obj["Expression"] = action.Expression;
                break;
            case MacroActionKind.If:
            case MacroActionKind.ElseIf:
            case MacroActionKind.While:
            case MacroActionKind.Loop:
            case MacroActionKind.Log:
                obj["Expression"] = action.Expression;
                break;
            case MacroActionKind.For:
                obj["VarName"] = action.VarName;
                obj["ParamA"] = action.ParamA;
                obj["ParamB"] = action.ParamB;
                obj["ParamC"] = action.ParamC;
                break;
            case MacroActionKind.Break:
            case MacroActionKind.Continue:
            case MacroActionKind.Else:
            case MacroActionKind.EndBlock:
                break;
        }

        return obj;
    }

    // ================= 宏文件管理 =================

    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "Data");

    private async Task<string?> PromptAsync(string title, string placeholder, string initial)
    {
        var box = new TextBox { Text = initial, PlaceholderText = placeholder };
        var dialog = new ContentDialog
        {
            Title = title,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = box,
            XamlRoot = Content.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? box.Text?.Trim() : null;
    }

    private static string Sanitize(string name)
        => string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));

    private void SelectByName(string name)
    {
        var hit = _macros.FirstOrDefault(m => m.Name == name);
        if (hit is not null) MacroList.SelectedItem = hit;
    }

    private async void OnNewMacro(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("新建宏", "例如：每日任务", "新建宏");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            Directory.CreateDirectory(DataDir);
            var id = Guid.NewGuid().ToString();
            var point = Native.GetCursorPosition();
            var json = new JsonObject
            {
                ["Id"] = id,
                ["Name"] = name,
                ["LoopEnabled"] = false,
                ["LoopCount"] = 1,
                ["LoopIntervalMs"] = 100,
                ["Actions"] = new JsonArray(new JsonObject
                {
                    ["Order"] = 0,
                    ["Type"] = "MouseClick",
                    ["X"] = point.X,
                    ["Y"] = point.Y,
                    ["Operation"] = "Click",
                }),
            };
            var path = Path.Combine(DataDir, $"{Sanitize(name)}_{id}.json");
            await File.WriteAllTextAsync(path, json.ToJsonString(new() { WriteIndented = true }));
            LoadMacros();
            SelectByName(name);
            MacroMessage.Text = $"已创建：{name}（默认动作 = 当前光标位置）";
        }
        catch (Exception ex)
        {
            MacroMessage.Text = "创建失败：" + ex.Message;
        }
    }

    private async void OnDuplicateMacro(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not MacroInfo macro) { MacroMessage.Text = "先选中一个宏"; return; }
        try
        {
            var newName = macro.Name + " 副本";
            var node = JsonNode.Parse(await File.ReadAllTextAsync(macro.FilePath)) ?? new JsonObject();
            var id = Guid.NewGuid().ToString();
            node["Id"] = id;
            node["Name"] = newName;
            var path = Path.Combine(DataDir, $"{Sanitize(newName)}_{id}.json");
            await File.WriteAllTextAsync(path, node.ToJsonString(new() { WriteIndented = true }));
            LoadMacros();
            SelectByName(newName);
            MacroMessage.Text = $"已复制为：{newName}";
        }
        catch (Exception ex)
        {
            MacroMessage.Text = "复制失败：" + ex.Message;
        }
    }

    private async void OnRenameMacro(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not MacroInfo macro) { MacroMessage.Text = "先选中一个宏"; return; }
        var name = await PromptAsync("重命名宏", "新的名称", macro.Name);
        if (string.IsNullOrWhiteSpace(name) || name == macro.Name) return;
        try
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(macro.FilePath)) ?? new JsonObject();
            node["Name"] = name;
            await File.WriteAllTextAsync(macro.FilePath, node.ToJsonString(new() { WriteIndented = true }));
            macro.Name = name;
            LoadMacros();
            SelectByName(name);
            MacroMessage.Text = $"已重命名为：{name}";
        }
        catch (Exception ex)
        {
            MacroMessage.Text = "重命名失败：" + ex.Message;
        }
    }

    private async void OnDeleteMacro(object sender, RoutedEventArgs e)
    {
        if (MacroList.SelectedItem is not MacroInfo macro) { MacroMessage.Text = "先选中一个宏"; return; }
        var dialog = new ContentDialog
        {
            Title = "删除宏",
            Content = $"确定永久删除「{macro.Name}」吗？此操作不可恢复。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            File.Delete(macro.FilePath);
            LoadMacros();
            MacroMessage.Text = $"已永久删除：{macro.Name}";
        }
        catch (Exception ex)
        {
            MacroMessage.Text = "删除失败：" + ex.Message;
        }
    }
    // ---- 窗口位置记忆（Win32，避开不可靠的 AppWindow 事件）----
    private const int GWLP_WNDPROC = -4;
    private const uint WM_CLOSE = 0x0010;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOMOVE = 0x0002;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private WndProcDelegate? _closeHook;
    private IntPtr _oldWndProc;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WinRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    private TrayIcon? _tray;
    private bool _exiting;
    private uint _taskbarCreatedMessage;

    /// <summary>拦截窗口消息：托盘回调、托盘重建、关闭时隐藏到托盘。</summary>
    private void InstallCloseHook()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

            _closeHook = (h, msg, w, l) =>
            {
                if (_tray is not null && _tray.HandleMessage(h, (int)msg, l)) return IntPtr.Zero;

                if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
                {
                    _tray?.ReAdd(h, TrayTip());
                    return IntPtr.Zero;
                }

                if (msg == WM_CLOSE)
                {
                    try
                    {
                        if (GetWindowRect(h, out var rect))
                        {
                            _settings.WindowX = rect.Left;
                            _settings.WindowY = rect.Top;
                            _settings.WindowWidth = rect.Right - rect.Left;
                            _settings.WindowHeight = rect.Bottom - rect.Top;
                        }
                    }
                    catch { }

                    // 关闭按钮默认改成「隐藏到托盘」，真正退出走托盘菜单/设置
                    if (!_exiting && _settings.MinimizeToTray)
                    {
                        _settings.Save();
                        HideToTray();
                        return IntPtr.Zero;
                    }

                    // 没开托盘但又正在跑：先确认，避免误关导致任务中断
                    if (!_exiting && (_clickRunning || _macroRunning))
                    {
                        DispatcherQueue.TryEnqueue(() => FaultGuard.RunAsync("tray", async () =>
                        {
                            if (!await ConfirmExitWhileRunningAsync()) return;
                            _exiting = true;
                            _tray?.Dispose();
                            _tray = null;
                            Close();
                        }));
                        return IntPtr.Zero;
                    }
                }

                return CallWindowProc(_oldWndProc, h, msg, w, l);
            };
            _oldWndProc = SetWindowLongPtr(hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_closeHook));
        }
        catch { }
    }

    // ================= 托盘 / 后台运行 =================

    private void SetupTray()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _tray = new TrayIcon
            {
                ShowRequested = () => DispatcherQueue.TryEnqueue(() => FaultGuard.Run("tray", ShowFromTray)),
                ToggleClickRequested = () => DispatcherQueue.TryEnqueue(() => FaultGuard.Run("click", ToggleClick)),
                ToggleMacroRequested = () => DispatcherQueue.TryEnqueue(() => FaultGuard.Run("macro", ToggleMacro)),
                ExitRequested = () => DispatcherQueue.TryEnqueue(() => FaultGuard.RunAsync("tray", ExitApplication)),
            };
            _tray.Add(hwnd, "轻点", Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));

            if (_settings.StartMinimized) DispatcherQueue.TryEnqueue(HideToTray);
        }
        catch (Exception ex)
        {
            Log.Write("托盘初始化失败: " + ex.Message);
        }
    }

    private string TrayTip()
    {
        if (_clickRunning) return Localization.T("轻点 · 连点中");
        if (_macroRunning) return Localization.T("轻点 · 宏运行中");
        return Localization.T("轻点 · 后台运行");
    }

    private void RefreshTrayState()
    {
        if (_tray is null) return;
        try
        {
            _tray.ClickRunning = _clickRunning;
            _tray.MacroRunning = _macroRunning;
            _tray.ClickHotkeyLabel = HotkeyCatalog.NameOf(_settings.ClickHotkey);
            _tray.MacroHotkeyLabel = HotkeyCatalog.NameOf(_settings.MacroHotkey);
            _tray.StatusText = _clickRunning
                ? $"连点中（{ModeLabel(_settings.ClickMode)}）"
                : _macroRunning ? "宏运行中" : "空闲";

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _tray.UpdateTooltip(hwnd, TrayTip());
        }
        catch { }
    }

    private void ShowFromTray()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, SW_SHOW);
            SetForegroundWindow(hwnd);
        }
        catch { }

        _statusTimer?.Start();
    }

    private void HideToTray()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, SW_HIDE);

            // 第一次隐藏时给个气泡，避免用户以为程序被关掉了
            if (!_settings.TrayHintShown)
            {
                _settings.TrayHintShown = true;
                _tray?.ShowBalloon(hwnd, Localization.T("仍在后台运行"),
                    Localization.IsEnglish
                        ? $"Click the tray icon to reopen; {HotkeyCatalog.NameOf(_settings.ClickHotkey)} click, {HotkeyCatalog.NameOf(_settings.MacroHotkey)} macro, {HotkeyCatalog.NameOf(_settings.EmergencyHotkey)} emergency stop"
                        : $"点托盘图标可重新打开；{HotkeyCatalog.NameOf(_settings.ClickHotkey)} 连点、{HotkeyCatalog.NameOf(_settings.MacroHotkey)} 宏、{HotkeyCatalog.NameOf(_settings.EmergencyHotkey)} 紧急停止");
            }
        }
        catch { }

        _statusTimer?.Stop();   // 隐藏后停掉状态刷新，进一步省电
        _settings.Save();
        RefreshTrayState();
    }

    private async Task ExitApplication()
    {
        if ((_clickRunning || _macroRunning) && !await ConfirmExitWhileRunningAsync()) return;

        _exiting = true;
        _tray?.Dispose();
        _tray = null;
        Close();
    }

    private async Task<bool> ConfirmExitWhileRunningAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "还有任务在运行",
            Content = "连点或宏仍在运行，退出会立即停止它们。确定要退出吗？",
            PrimaryButtonText = "退出",
            CloseButtonText = "继续运行",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void RestoreWindowBounds()
    {
        if (_settings.WindowWidth <= 0 || _settings.WindowHeight <= 0) return;
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (_settings.WindowX != int.MinValue && _settings.WindowY != int.MinValue)
            {
                SetWindowPos(hwnd, IntPtr.Zero, _settings.WindowX, _settings.WindowY, _settings.WindowWidth, _settings.WindowHeight, SWP_NOZORDER);
            }
            else
            {
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, _settings.WindowWidth, _settings.WindowHeight, SWP_NOMOVE | SWP_NOZORDER);
            }
        }
        catch { }
    }



    // ================= 录制 / 回放 =================

    private void OnRecordOptionChanged(object sender, RoutedEventArgs e) => SaveRecordOptions();

    private void OnRecordOptionChanged(NumberBox sender, NumberBoxValueChangedEventArgs e) => SaveRecordOptions();

    private void SaveRecordOptions()
    {
        if (_suppressOptions) return;
        _settings.RecordCountdownSeconds = (int)Math.Clamp(RecordCountdownBox.Value, 0, 5);
        _settings.RecordWheel = RecordWheelCheck.IsChecked == true;
        _settings.RecordKeys = RecordKeysCheck.IsChecked == true;
        _settings.RecordMouseMove = RecordMoveCheck.IsChecked == true;
        _settings.SimplifyRecording = SimplifyCheck.IsChecked == true;
        _settings.Save();
    }

    private void ApplyRecorderOptionsUi()
    {
        _suppressOptions = true;
        RecordCountdownBox.Value = _settings.RecordCountdownSeconds;
        RecordWheelCheck.IsChecked = _settings.RecordWheel;
        RecordKeysCheck.IsChecked = _settings.RecordKeys;
        RecordMoveCheck.IsChecked = _settings.RecordMouseMove;
        SimplifyCheck.IsChecked = _settings.SimplifyRecording;
        JitterMsBox.Value = _settings.ClickJitterMs;
        JitterPxBox.Value = _settings.ClickJitterPx;
        ApplyClickModeUi();
        _suppressOptions = false;
    }

    private static readonly string[] ClickModes = { "Single", "Double", "Hold", "Alternate", "Burst" };

    private void ApplyClickModeUi()
    {
        var index = Array.IndexOf(ClickModes, _settings.ClickMode);
        ClickModeBox.SelectedIndex = index >= 0 ? index : 0;
        DoubleGapBox.Value = _settings.DoubleGapMs;
        HoldBox.Value = _settings.HoldMs;
        BurstCountBox.Value = _settings.BurstCount;
        BurstPauseBox.Value = _settings.BurstPauseMs;
        UpdateModeVisibility();
    }

    private void UpdateModeVisibility()
    {
        var mode = _settings.ClickMode;
        DoubleGapPanel.Visibility = mode == "Double" ? Visibility.Visible : Visibility.Collapsed;
        HoldPanel.Visibility = mode == "Hold" ? Visibility.Visible : Visibility.Collapsed;
        BurstPanel.Visibility = mode == "Burst" ? Visibility.Visible : Visibility.Collapsed;

        // 单点/左右交替没有参数，整行隐藏，界面更干净
        ModeParamRow.Visibility = mode is "Double" or "Hold" or "Burst"
            ? Visibility.Visible
            : Visibility.Collapsed;

        (ModeParamTitle.Text, ModeParamDesc.Text) = mode switch
        {
            "Double" => ("双击参数", "每次触发连续点两下"),
            "Hold" => ("长按参数", "按下保持指定时间后松开"),
            "Alternate" => ("左右交替", "每次触发交替使用左键和右键"),
            "Burst" => ("连点后停顿", "每轮连点若干次，然后停顿一段时间"),
            _ => ("模式参数", "当前模式无需额外参数"),
        };
    }

    private void SetModeControlsEnabled(bool enabled)
    {
        ClickModeBox.IsEnabled = enabled;
        DoubleGapBox.IsEnabled = enabled;
        HoldBox.IsEnabled = enabled;
        BurstCountBox.IsEnabled = enabled;
        BurstPauseBox.IsEnabled = enabled;
        ModeHint.Text = enabled
            ? "修改后立即保存，下次开始连点生效 · 会保存到当前选中的宏"
            : "连点进行中：停止后才能修改模式（按 F8 或 F12）";
    }

    private static string ModeLabel(string mode) => Localization.T(mode switch
    {
        "Double" => "双击",
        "Hold" => "长按",
        "Alternate" => "左右交替",
        "Burst" => "连点后停顿",
        _ => "单点",
    });

    private void OnClickModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressOptions) return;
        var index = ClickModeBox.SelectedIndex;
        _settings.ClickMode = index >= 0 && index < ClickModes.Length ? ClickModes[index] : "Single";
        _settings.Save();
        UpdateModeVisibility();
        PersistClickPresetToSelectedMacro();
    }

    private void OnModeParamChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_suppressOptions) return;
        _settings.DoubleGapMs = (int)Math.Clamp(DoubleGapBox.Value, 10, 1000);
        _settings.HoldMs = (int)Math.Clamp(HoldBox.Value, 20, 5000);
        _settings.BurstCount = (int)Math.Clamp(BurstCountBox.Value, 1, 50);
        _settings.BurstPauseMs = (int)Math.Clamp(BurstPauseBox.Value, 50, 60000);
        _settings.Save();
        PersistClickPresetToSelectedMacro();
    }

    /// <summary>选中宏时把该宏自己的连点配置套用到「鼠标连点」页。</summary>
    private void ApplyMacroClickPreset(MacroInfo macro)
    {
        if (_applyingMacroPreset) return;
        _applyingMacroPreset = true;
        try
        {
            _settings.ClickMode = ClickModes.Contains(macro.ClickMode) ? macro.ClickMode : "Single";
            _settings.DoubleGapMs = Math.Clamp(macro.ClickDoubleGapMs, 10, 1000);
            _settings.HoldMs = Math.Clamp(macro.ClickHoldMs, 20, 5000);
            _settings.BurstCount = Math.Clamp(macro.ClickBurstCount, 1, 50);
            _settings.BurstPauseMs = Math.Clamp(macro.ClickBurstPauseMs, 50, 60000);
            _settings.ClickJitterMs = Math.Clamp(macro.ClickJitterMs, 0, 500);
            _settings.ClickJitterPx = Math.Clamp(macro.ClickJitterPx, 0, 30);
            _settings.LastIntervalMs = Math.Clamp(macro.ClickIntervalMs, 1, 60000);

            ApplyRecorderOptionsUi();
            IntervalBox.Value = _settings.LastIntervalMs;
            UpdateModeVisibility();
        }
        finally
        {
            _applyingMacroPreset = false;
        }
    }

    /// <summary>把「鼠标连点」页当前配置写回选中的宏。</summary>
    private void PersistClickPresetToSelectedMacro()
    {
        if (_applyingMacroPreset) return;
        if (MacroList?.SelectedItem is not MacroInfo macro) return;

        macro.ClickMode = _settings.ClickMode;
        macro.ClickIntervalMs = Math.Max(1, (int)Math.Round(IntervalBox.Value));
        macro.ClickDoubleGapMs = _settings.DoubleGapMs;
        macro.ClickHoldMs = _settings.HoldMs;
        macro.ClickBurstCount = _settings.BurstCount;
        macro.ClickBurstPauseMs = _settings.BurstPauseMs;
        macro.ClickJitterMs = _settings.ClickJitterMs;
        macro.ClickJitterPx = _settings.ClickJitterPx;

        MacroStore.SaveClickPreset(macro);
        if (MacroClickPresetText is not null) MacroClickPresetText.Text = macro.ClickPresetText;
    }

    private void OnJitterChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_suppressOptions) return;
        _settings.ClickJitterMs = (int)Math.Clamp(JitterMsBox.Value, 0, 500);
        _settings.ClickJitterPx = (int)Math.Clamp(JitterPxBox.Value, 0, 30);
        _settings.Save();
        PersistClickPresetToSelectedMacro();
    }

    private InputRecorder? _recorder;
    private DispatcherTimer? _recordTimer;
    private string? _lastRecordedName;
    private CancellationTokenSource? _recordCountdownCts;

    private void OnToggleRecording(object sender, RoutedEventArgs e)
    {
        FaultGuard.Reset("record");

        // 整个录制流程单独隔离：录制挂了不影响连点/宏/托盘
        FaultGuard.RunAsync("record", async () =>
        {
            if (_recorder is { IsRecording: true })
            {
                StopRecordingAndSave();
                return;
            }

            if (_recordCountdownCts is { IsCancellationRequested: false })
            {
                _recordCountdownCts.Cancel();
                return;
            }

            await StartRecording();
        }, 3);
    }

    private async Task StartRecording()
    {
        // 录制期间不允许同时跑连点/宏，避免把程序注入的点击录进去
        StopClicks();
        StopMacro();

        _recordCountdownCts?.Cancel();
        var cts = new CancellationTokenSource();
        _recordCountdownCts = cts;

        RecordButton.Content = "取消录制";
        ReplayStatus.Text = string.Empty;

        var countdown = Math.Clamp(_settings.RecordCountdownSeconds, 0, 5);
        try
        {
            for (var i = countdown; i > 0; i--)
            {
                RecordStatus.Text = $"{i} 秒后开始录制…（点按钮或按 F12 可取消）";
                await Task.Delay(1000, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            RecordButton.Content = "开始录制";
            RecordStatus.Text = "已取消录制";
            return;
        }
        catch (Exception ex)
        {
            RecordButton.Content = "开始录制";
            RecordStatus.Text = "录制启动失败（已记录日志）";
            FaultGuard.Register("record", ex, 3);
            return;
        }

        _recordCountdownCts = null;   // 倒计时结束，清掉令牌，避免被误判成"仍在倒计时"

        RecordStatus.Text = "录制中… 0 个事件";

        _recorder?.Dispose();
        _recorder = new InputRecorder();
        _recorder.Start(
            new[] { _settings.ClickHotkey, _settings.MacroHotkey, _settings.EmergencyHotkey },
            _settings.RecordWheel,
            _settings.RecordKeys,
            _settings.RecordMouseMove);

        RecordButton.Content = "停止并保存";

        _recordTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _recordTimer.Tick -= OnRecordTick;
        _recordTimer.Tick += OnRecordTick;
        _recordTimer.Start();

        Log.Write("录制开始");
    }

    private void OnRecordTick(object? sender, object e)
    {
        if (_recorder is not { IsRecording: true }) return;
        RecordStatus.Text = $"录制中… {_recorder.EventCount} 个事件（F12 可停止并保存）";
    }

    private void StopRecordingAndSave()
    {
        if (_recorder is null) return;

        _recorder.Stop();
        _recordTimer?.Stop();

        var events = _recorder.Events.ToList();
        _recorder.Dispose();
        _recorder = null;
        RecordButton.Content = "开始录制";

        // 用鼠标点「停止并保存」时，那次点击会先被录进去；把落在本程序窗口内的尾部点击剔除
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (GetWindowRect(hwnd, out var windowRect))
            {
                while (events.Count > 0)
                {
                    var last = events[^1];
                    var inside = last.X >= windowRect.Left && last.X <= windowRect.Right &&
                                 last.Y >= windowRect.Top && last.Y <= windowRect.Bottom;
                    if (last.Kind == RecordedKind.MouseClick && inside) events.RemoveAt(events.Count - 1);
                    else break;
                }
            }
        }
        catch { }

        if (events.Count == 0)
        {
            RecordStatus.Text = "没有录到任何事件";
            return;
        }

        try
        {
            var actions = new JsonArray();
            long last = 0;
            var order = 0;

            foreach (var item in events)
            {
                if (order >= 18000)
                {
                    Log.Write("录制动作数达到上限，已截断后续事件");
                    break;
                }

                var deltaMs = item.ElapsedMs - last;
                last = item.ElapsedMs;

                if (deltaMs > 0)
                {
                    actions.Add(new JsonObject
                    {
                        ["Order"] = order++,
                        ["Type"] = "Wait",
                        ["WaitSeconds"] = Math.Round(Math.Min(deltaMs, 60000) / 1000.0, 3),
                    });
                }

                switch (item.Kind)
                {
                    case RecordedKind.MouseClick:
                        actions.Add(new JsonObject
                        {
                            ["Order"] = order++,
                            ["Type"] = "MouseClick",
                            ["X"] = item.X,
                            ["Y"] = item.Y,
                            ["Operation"] = item.Operation,
                            ["PositionMode"] = "Absolute",
                        });
                        break;

                    case RecordedKind.MouseMove:
                        actions.Add(new JsonObject
                        {
                            ["Order"] = order++,
                            ["Type"] = "MouseClick",
                            ["X"] = item.X,
                            ["Y"] = item.Y,
                            ["Operation"] = "MoveTo",
                            ["PositionMode"] = "Absolute",
                        });
                        break;

                    case RecordedKind.MouseScroll:
                        actions.Add(new JsonObject
                        {
                            ["Order"] = order++,
                            ["Type"] = "MouseScroll",
                            ["Direction"] = item.Operation,
                            ["Notches"] = item.Notches,
                            ["X"] = item.X,
                            ["Y"] = item.Y,
                        });
                        break;

                    default:
                        actions.Add(new JsonObject
                        {
                            ["Order"] = order++,
                            ["Type"] = "KeyPress",
                            ["VirtualKey"] = item.VirtualKey,
                            ["Modifiers"] = item.Modifiers,
                        });
                        break;
                }
            }

            if (_settings.SimplifyRecording)
            {
                SimplifyMoveActions(actions);
            }

            var name = "录制_" + DateTime.Now.ToString("MMdd_HHmmss");
            var id = Guid.NewGuid().ToString();
            var macro = new JsonObject
            {
                ["Id"] = id,
                ["Name"] = name,
                ["LoopEnabled"] = false,
                ["LoopCount"] = 1,
                ["LoopIntervalMs"] = 100,
                ["Actions"] = actions,
            };

            var path = Path.Combine(DataDirectory, $"{name}_{id}.json");
            File.WriteAllText(path, macro.ToJsonString(new() { WriteIndented = true }));

            _lastRecordedName = name;
            LoadMacros();
            SelectByName(name);

            RecordStatus.Text = $"已保存：{name}（{events.Count} 个事件）";
            ReplayStatus.Text = "已选中该宏，按 F9 或点下方按钮回放";
            Log.Write($"录制保存: {name}, 事件 {events.Count}");

            if (_settings.AutoReplayAfterRecording)
            {
                ReplayStatus.Text = "自动回放中（F12 停止）";
                ToggleMacro();
            }
        }
        catch (Exception ex)
        {
            RecordStatus.Text = "保存录制失败：" + ex.Message;
            Log.Write("保存录制失败: " + ex);
        }
    }

    private static double JsonNumber(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<double>(out var number) ? number : 0;

    /// <summary>轨迹简化：用 Douglas–Peucker 去掉近似直线上的移动点。</summary>
    private static void SimplifyMoveActions(JsonArray actions, double epsilon = 1.5)
    {
        var points = new List<(int Index, double X, double Y)>();
        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i] is not JsonObject obj) continue;

            var type = obj["Type"] is JsonValue t && t.TryGetValue<string>(out var typeName) ? typeName : null;
            var operation = obj["Operation"] is JsonValue o && o.TryGetValue<string>(out var op) ? op : null;
            if (type != "MouseClick" || operation != "MoveTo") continue;

            points.Add((i, JsonNumber(obj["X"]), JsonNumber(obj["Y"])));
        }

        if (points.Count < 3) return;

        var keep = new bool[points.Count];
        keep[0] = true;
        keep[^1] = true;
        SimplifyRange(points, 0, points.Count - 1, epsilon, keep);

        var remove = new List<int>();
        for (var i = 0; i < points.Count; i++)
        {
            if (!keep[i]) remove.Add(points[i].Index);
        }

        for (var i = remove.Count - 1; i >= 0; i--)
        {
            actions.RemoveAt(remove[i]);
        }

        Log.Write($"轨迹简化：{points.Count} → {points.Count - remove.Count} 个移动点");
    }

    private static void SimplifyRange(
        List<(int Index, double X, double Y)> points,
        int first, int last, double epsilon, bool[] keep)
    {
        if (last <= first + 1) return;

        double maxDistance = 0;
        var maxIndex = first;

        for (var i = first + 1; i < last; i++)
        {
            var distance = PerpendicularDistance(points[i], points[first], points[last]);
            if (distance > maxDistance)
            {
                maxDistance = distance;
                maxIndex = i;
            }
        }

        if (maxDistance <= epsilon) return;

        keep[maxIndex] = true;
        SimplifyRange(points, first, maxIndex, epsilon, keep);
        SimplifyRange(points, maxIndex, last, epsilon, keep);
    }

    private static double PerpendicularDistance(
        (int Index, double X, double Y) point,
        (int Index, double X, double Y) start,
        (int Index, double X, double Y) end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;

        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9)
        {
            return Math.Sqrt((point.X - start.X) * (point.X - start.X) + (point.Y - start.Y) * (point.Y - start.Y));
        }

        var t = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / (dx * dx + dy * dy);
        t = Math.Clamp(t, 0, 1);
        var projX = start.X + t * dx;
        var projY = start.Y + t * dy;

        return Math.Sqrt((point.X - projX) * (point.X - projX) + (point.Y - projY) * (point.Y - projY));
    }

    private void OnReplayLast(object sender, RoutedEventArgs e)    {
        if (_lastRecordedName is null)
        {
            ReplayStatus.Text = "还没有录制内容";
            return;
        }

        SelectByName(_lastRecordedName);
        if (!_macroRunning) ToggleMacro();
        ReplayStatus.Text = "回放中（F12 停止）";
    }

    // ================= 配置导出 / 导入 =================

    private static string DataDirectory => Path.Combine(AppContext.BaseDirectory, "Data");

    private async Task<Windows.Storage.StorageFile?> PickSaveZipAsync(string suggestedName)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker();
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
        picker.FileTypeChoices.Add("配置文件", new List<string> { ".zip" });
        picker.SuggestedFileName = suggestedName;
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSaveFileAsync();
    }

    private async Task<Windows.Storage.StorageFile?> PickOpenZipAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFileAsync();
    }

    private async void OnExportConfig(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await PickSaveZipAsync($"连点器配置_{DateTime.Now:yyyyMMdd_HHmm}");
            if (file is null) return;

            var staging = Path.Combine(Path.GetTempPath(), "wuc-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);

            // 设置：清掉与机器绑定的窗口位置，保证跨机器可用
            var portable = new AppSettings
            {
                ClickHotkey = _settings.ClickHotkey,
                MacroHotkey = _settings.MacroHotkey,
                EmergencyHotkey = _settings.EmergencyHotkey,
                MacroCountdownSeconds = _settings.MacroCountdownSeconds,
                DefaultClickIntervalMs = _settings.DefaultClickIntervalMs,
                ClickLimit = _settings.ClickLimit,
                Theme = _settings.Theme,
                ClickCountdown = _settings.ClickCountdown,
                LastMacroName = _settings.LastMacroName,
                AccentColor = _settings.AccentColor,
                SoundFeedback = _settings.SoundFeedback,
                Language = _settings.Language,
                LastTabIndex = _settings.LastTabIndex,
                MinimizeToTray = _settings.MinimizeToTray,
                StartMinimized = _settings.StartMinimized,
                Topmost = _settings.Topmost,
                AutoHideOnRun = _settings.AutoHideOnRun,
                BeepKind = _settings.BeepKind,
                AutoReplayAfterRecording = _settings.AutoReplayAfterRecording,
                LegacyClickCompat = _settings.LegacyClickCompat,
                RecordCountdownSeconds = _settings.RecordCountdownSeconds,
                RecordWheel = _settings.RecordWheel,
                RecordKeys = _settings.RecordKeys,
                RecordMouseMove = _settings.RecordMouseMove,
                SimplifyRecording = _settings.SimplifyRecording,
                TrayHintShown = false,   // 新机器上重新提示一次
                AutoStart = false,   // 开机自启与机器绑定，不随配置迁移
                WindowX = int.MinValue,
                WindowY = int.MinValue,
                WindowWidth = 0,
                WindowHeight = 0,
            };
            var json = System.Text.Json.JsonSerializer.Serialize(portable, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(staging, "settings.json"), json);

            // 宏（排除 settings.json，避免覆盖上面写的可移植设置）
            foreach (var macro in Directory.EnumerateFiles(DataDirectory, "*.json"))
            {
                var name = Path.GetFileName(macro);
                if (string.Equals(name, "settings.json", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(macro, Path.Combine(staging, name), overwrite: true);
            }

            // 找图用的截图模板（Data\screenshots）
            var shots = Path.Combine(DataDirectory, "screenshots");
            if (Directory.Exists(shots))
            {
                var shotTarget = Path.Combine(staging, "screenshots");
                Directory.CreateDirectory(shotTarget);

                foreach (var image in Directory.EnumerateFiles(shots))
                {
                    var ext = Path.GetExtension(image).ToLowerInvariant();
                    if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
                    {
                        File.Copy(image, Path.Combine(shotTarget, Path.GetFileName(image)), overwrite: true);
                    }
                }
            }

            await File.WriteAllTextAsync(Path.Combine(staging, "manifest.txt"),
                $"WinUIClicker 配置包{Environment.NewLine}导出时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}版本: 1");

            if (File.Exists(file.Path)) File.Delete(file.Path);
            System.IO.Compression.ZipFile.CreateFromDirectory(staging, file.Path);
            try { Directory.Delete(staging, true); } catch { }

            SettingsMessage.Text = "已导出到 " + file.Path;
        }
        catch (Exception ex)
        {
            SettingsMessage.Text = "导出失败：" + ex.Message;
            Log.Write("导出失败: " + ex);
        }
    }

    private async void OnImportConfig(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await PickOpenZipAsync();
            if (file is null) return;

            var dialog = new ContentDialog
            {
                Title = "导入配置",
                Content = "将覆盖当前设置与同名宏，确定继续？",
                PrimaryButtonText = "导入",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var staging = Path.Combine(Path.GetTempPath(), "wuc-import-" + Guid.NewGuid().ToString("N"));
            if (!SafePackage.TryExtract(file.Path, staging, out var packageError))
            {
                SettingsMessage.Text = "导入被拒绝：" + packageError;
                Log.Write("[安全] 导入被拒绝: " + packageError);
                return;
            }

            var imported = 0;
            foreach (var source in Directory.EnumerateFiles(staging, "*.json"))
            {
                var name = Path.GetFileName(source);
                if (string.Equals(name, "settings.json", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(source, Path.Combine(DataDirectory, name), overwrite: true);
                imported++;
            }

            // 导入截图模板（如果配置包里带了）
            var shotSource = Path.Combine(staging, "screenshots");
            if (Directory.Exists(shotSource))
            {
                var shotTarget = Path.Combine(DataDirectory, "screenshots");
                Directory.CreateDirectory(shotTarget);
                foreach (var image in Directory.EnumerateFiles(shotSource))
                {
                    File.Copy(image, Path.Combine(shotTarget, Path.GetFileName(image)), overwrite: true);
                }
            }

            var settingsFile = Path.Combine(staging, "settings.json");
            if (File.Exists(settingsFile))
            {
                var text = await File.ReadAllTextAsync(settingsFile);
                var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(text,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded is not null)
                {
                    loaded.WindowX = int.MinValue;
                    loaded.WindowY = int.MinValue;
                    loaded.WindowWidth = 0;
                    loaded.WindowHeight = 0;
                    loaded.Save();

                    _settings = AppSettings.Load();
                    EnsureUniqueHotkeys();                 // 导入的热键也去重
                    ApplyAutoStart(_settings.AutoStart);   // 让注册表与本机配置一致
                    ApplyTopmost(_settings.Topmost);       // 导入的置顶偏好也要生效
                    ApplyTheme();
                    ApplyAccent(_settings.AccentColor);
                    ApplySettingsToUi();
                    RefreshTrayState();
                    _keyHook?.Dispose();
                    _keyHook = null;
                    StartHook();
                }
            }

            Directory.Delete(staging, true);
            LoadMacros();
            SettingsMessage.Text = $"已导入 {imported} 个宏与设置";
        }
        catch (Exception ex)
        {
            SettingsMessage.Text = "导入失败：" + ex.Message;
            FaultGuard.Register("import", ex);
            Log.Write("导入失败: " + ex);
        }
    }

    // ================= 通用选项 =================

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    private void Beep(bool start)    {
        if (!_settings.SoundFeedback) return;

        // 类型可配置：信息 / 警告 / 错误
        var kind = _settings.BeepKind is 0x10 or 0x30 or 0x40 ? (uint)_settings.BeepKind : 0x40u;
        MessageBeep(start ? kind : 0x30u);
    }

    private void OnBehaviorOptionChanged(object sender, RoutedEventArgs e) => OnBehaviorToggle();

    private void OnBehaviorToggle()
    {
        if (_suppressToggle) return;

        _settings.Topmost = TopmostSwitch.IsOn;
        _settings.AutoHideOnRun = AutoHideSwitch.IsOn;
        _settings.AutoReplayAfterRecording = AutoReplaySwitch.IsOn;
        _settings.Save();

        ApplyTopmost(_settings.Topmost);
        UpdateSummary();
        SettingsMessage.Text = Localization.T("已保存并生效");
    }

    /// <summary>语言切换：立即应用到界面，保存设置后记住。</summary>
    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingsReady || LanguageBox.SelectedIndex < 0) return;

        var language = LanguageBox.SelectedIndex == 1 ? "en" : "zh";
        if (string.Equals(_settings.Language, language, StringComparison.OrdinalIgnoreCase)) return;

        _settings.Language = language;
        Localization.SetLanguage(language);
        Title = Localization.T("轻点");
        Localization.Apply(Content as FrameworkElement);

        // 动态文案（概览/提示/状态）按新语言重建
        UpdateSummary();
        UpdateIntervalHint();
        UpdateClickLimitHint();
        RefreshHeaderChips();
        RefreshActionButtons();
        RefreshTrayState();
        MarkDirty();
        SettingsMessage.Text = Localization.T("界面语言已切换，保存后记住");
    }

    private bool _welcomeShown;

    private async void OnShowHelp(object sender, RoutedEventArgs e) => await ShowHelpDialogAsync();

    /// <summary>首次启动引导：三句话说明怎么用。</summary>
    private async Task ShowWelcomeAsync()
    {
        if (_welcomeShown) return;
        _welcomeShown = true;

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("三步上手"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        foreach (var line in new[]
                 {
                     Localization.T("1. 把鼠标移到要点击的位置"),
                     Localization.T("2. 按 F8 开始连点，按 F12 随时停止"),
                     Localization.T("3. 需要重复一套操作？去「录制回放」录一遍即可"),
                 })
        {
            panel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        }

        var hide = new CheckBox { Content = Localization.T("不再显示") };

        var dialog = new ContentDialog
        {
            Title = Localization.T("欢迎使用轻点"),
            Content = new StackPanel { Spacing = 8, Children = { panel, hide } },
            PrimaryButtonText = Localization.T("开始使用"),
            SecondaryButtonText = Localization.T("查看帮助"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary) await ShowHelpDialogAsync();

        if (hide.IsChecked == true)
        {
            _settings.OnboardingDone = true;
            _settings.Save();
        }
    }

    /// <summary>内置帮助：热键、快速开始、脚本与文档入口。</summary>
    private async Task ShowHelpDialogAsync()
    {
        var panel = new StackPanel { Spacing = 10 };

        void Section(string title, params string[] lines)
        {
            panel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 0),
            });
            foreach (var line in lines)
            {
                panel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
            }
        }

        Section(Localization.T("热键"),
            Localization.T("F8 开始/停止连点 · F9 开始/停止宏 · F12 紧急停止"));

        Section(Localization.T("快速开始"),
            Localization.T("1. 设置点击间隔，按 F8 开始，按 F12 停止"),
            Localization.T("2. 宏：在「鼠标宏」里新建动作或录制一段，按 F9 运行"),
            Localization.T("3. 脚本：点「脚本…」支持变量、条件、循环，一行行写清楚"));

        Section(Localization.T("小技巧"),
            Localization.T("· 点 × 会收进托盘，热键继续有效"),
            Localization.T("· 程序以管理员运行时才能操作管理员程序"),
            Localization.T("· 设置页可切换界面语言（即时生效）"));

        var docs = new HyperlinkButton
        {
            Content = Localization.T("打开 GitHub 文档"),
            Padding = new Thickness(0),
        };
        docs.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "https://github.com/potatocat66/qingdian") { UseShellExecute = true });
            }
            catch { }
        };
        panel.Children.Add(docs);

        var dialog = new ContentDialog
        {
            Title = Localization.T("使用帮助"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 460 },
            CloseButtonText = Localization.T("知道了"),
            XamlRoot = Content.XamlRoot,
        };
        await dialog.ShowAsync();
    }
    /// <summary>页头热键胶囊按当前语言重建。</summary>
    private void RefreshHeaderChips()
    {
        ChipClick.Text = $"{HotkeyCatalog.NameOf(_settings.ClickHotkey)}  {Localization.T("连点")}";
        ChipMacro.Text = $"{HotkeyCatalog.NameOf(_settings.MacroHotkey)}  {Localization.T("宏")}";
        ChipStop.Text = $"{HotkeyCatalog.NameOf(_settings.EmergencyHotkey)}  {Localization.T("紧急停止")}";
    }

    /// <summary>开始/停止按钮文字按当前语言重建。</summary>
    private void RefreshActionButtons()
    {
        var clickKey = HotkeyCatalog.NameOf(_settings.ClickHotkey);
        var macroKey = HotkeyCatalog.NameOf(_settings.MacroHotkey);
        ToggleButton.Content = _clickRunning
            ? Localization.F("停止连点（{0}）", clickKey)
            : Localization.F("开始连点（{0}）", clickKey);
        MacroToggleButton.Content = _macroRunning
            ? Localization.F("停止宏（{0}）", macroKey)
            : Localization.F("开始宏（{0}）", macroKey);
    }

    private void OnBehaviorOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggle) return;

        _settings.BeepKind = BeepKindBox.SelectedIndex switch { 1 => 0x30, 2 => 0x10, _ => 0x40 };
        _settings.Save();
        UpdateSummary();

        // 立刻试听一次（尊重「运行提示音」总开关）
        if (_settings.SoundFeedback) MessageBeep((uint)_settings.BeepKind);
    }

    /// <summary>设置页顶部概览：热键 / 模式 / 外观 / 后台状态。</summary>
    private void UpdateSummary()
    {
        if (SummaryHotkeys is null) return;

        SummaryHotkeys.Text =
            $"{HotkeyCatalog.NameOf(_settings.ClickHotkey)} · {HotkeyCatalog.NameOf(_settings.MacroHotkey)} · {HotkeyCatalog.NameOf(_settings.EmergencyHotkey)}";

        SummaryMode.Text = $"{ModeLabel(_settings.ClickMode)} · {Math.Max(1, (int)Math.Round(IntervalBox?.Value ?? _settings.LastIntervalMs))}ms";

        SummaryTheme.Text = _settings.Theme switch
        {
            "Light" => $"{Localization.T("浅色")} · {_settings.AccentColor}",
            "Dark" => $"{Localization.T("深色")} · {_settings.AccentColor}",
            _ => $"{Localization.T("跟随系统")} · {_settings.AccentColor}",
        };

        SummaryTray.Text = _settings.MinimizeToTray
            ? Localization.T(_settings.AutoHideOnRun ? "托盘 · 运行时隐藏" : "托盘常驻")
            : Localization.T("关闭即退出");
    }

    private void OnTrayOptionChanged()
    {
        if (_suppressToggle) return;
        _settings.MinimizeToTray = MinimizeToTraySwitch.IsOn;
        _settings.StartMinimized = StartMinimizedSwitch.IsOn;
        _settings.Save();
        UpdateSummary();
        SettingsMessage.Text = Localization.T("托盘设置已保存");
    }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001;

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private async void OnRelaunchElevated(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WinUIClicker.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            });

            await ExitApplication();
        }
        catch (Exception ex)
        {
            SettingsMessage.Text = "提权已取消或失败：" + ex.Message;
            Log.Write("提权失败: " + ex.Message);
        }
    }

    private void OnLegacyCompatChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;

        _settings.LegacyClickCompat = LegacyCompatSwitch.IsOn;
        _settings.Save();
        Native.LegacyClickMode = _settings.LegacyClickCompat;
        SettingsMessage.Text = _settings.LegacyClickCompat ? "已切换为旧版点击接口" : "已切换为标准点击接口";
    }

    private void ApplyTopmost(bool enabled)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            SetWindowPos(hwnd, enabled ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
        }
        catch (Exception ex)
        {
            Log.Write("置顶设置失败: " + ex.Message);
        }
    }

    private void ApplyAutoStart(bool enabled)
    {
        try
        {
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (key is null) return;

            if (enabled)
            {
                key.SetValue("WinUIClicker", "\"" + Environment.ProcessPath + "\"");
            }
            else if (key.GetValue("WinUIClicker") is not null)
            {
                key.DeleteValue("WinUIClicker", throwOnMissingValue: false);
            }

            _settings.AutoStart = enabled;
            _settings.Save();
        }
        catch (Exception ex)
        {
            Log.Write("设置开机启动失败: " + ex.Message);
        }
    }

    private void UpdateIntervalHint()
    {
        var value = IntervalBox.Value;
        if (double.IsNaN(value) || value <= 0)
        {
            IntervalHint.Text = string.Empty;
            return;
        }
        IntervalHint.Text = Localization.F("≈ 每秒 {0} 次", Math.Round(1000d / value, 1));
    }
}




































