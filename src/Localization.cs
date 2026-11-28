using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinuiClicker;

/// <summary>
/// 轻量级界面本地化：中文为源语言，英文通过静态词典翻译。
/// 语言在启动时应用（切换后重启生效），静态 XAML 文案会自动遍历界面翻译，
/// 代码动态生成的关键文案用 <see cref="T(string)"/> 包装。
/// </summary>
public static class Localization
{
    /// <summary>当前界面语言：zh / en。</summary>
    public static string Current { get; private set; } = "zh";

    public static bool IsEnglish => Current == "en";

    public static void SetLanguage(string? language)
        => Current = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";

    /// <summary>翻译中文文案；词典没有条目时原样返回。</summary>
    public static string T(string chinese)
        => IsEnglish && LocalizationStrings.En.TryGetValue(chinese, out var english) ? english : chinese;

    /// <summary>直接给定两种语言（用于拼装类的短标签）。</summary>
    public static string T(string chinese, string english) => IsEnglish ? english : chinese;

    /// <summary>
    /// 格式化翻译：模板使用 {0} {1} 占位符（与翻译表一致），
    /// 例如 F("运行中 · 已点击 {0} 次", count)。
    /// </summary>
    public static string F(string chineseTemplate, params object?[] args)
    {
        if (IsEnglish && LocalizationStrings.En.TryGetValue(chineseTemplate, out var englishTemplate))
        {
            return Format(englishTemplate, args);
        }
        return Format(chineseTemplate, args);
    }

    private static string Format(string template, object?[] args)
    {
        if (args.Length == 0) return template;
        try
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    /// <summary>启动时遍历可视树翻译静态文案。</summary>
    public static void Apply(FrameworkElement? root)
    {
        if (!IsEnglish || root is null) return;

        Walk(root);
    }

    private static void Walk(DependencyObject node)
    {
        Translate(node);

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
    }

    private static void Translate(DependencyObject node)
    {
        switch (node)
        {
            case TextBlock textBlock when !string.IsNullOrEmpty(textBlock.Text):
                textBlock.Text = T(textBlock.Text);
                break;

            case TabViewItem tab when tab.Header is string header:
                tab.Header = T(header);
                break;

            case ComboBoxItem item when item.Content is string content:
                item.Content = T(content);
                break;

            case ToggleSwitch toggle:
                if (toggle.OnContent is string on) toggle.OnContent = T(on);
                if (toggle.OffContent is string off) toggle.OffContent = T(off);
                break;

            case TextBox box when !string.IsNullOrEmpty(box.PlaceholderText):
                box.PlaceholderText = T(box.PlaceholderText);
                break;

            case ContentControl control when control.Content is string content:
                control.Content = T(content);
                break;
        }

        if (ToolTipService.GetToolTip(node) is string tooltip && !string.IsNullOrEmpty(tooltip))
        {
            ToolTipService.SetToolTip(node, T(tooltip));
        }
    }
}
