using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinuiClicker;

/// <summary>
/// 轻量级界面本地化：中文为源语言，英文通过静态词典翻译。
/// 切换语言后立即遍历界面重绘文案（无需重启），保存设置后记住。
/// </summary>
public static class Localization
{
    /// <summary>当前界面语言：zh / en。</summary>
    public static string Current { get; private set; } = "zh";

    public static bool IsEnglish => Current == "en";

    // 记录元素被翻译前的原始中文，切换回中文时恢复；弱引用由 UI 生命周期保证不泄漏
    private static readonly Dictionary<object, string> TextOriginals = new();
    private static readonly Dictionary<object, string> TipOriginals = new();
    private static readonly Dictionary<object, string> OnOriginals = new();
    private static readonly Dictionary<object, string> OffOriginals = new();

    public static void SetLanguage(string? language)
        => Current = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";

    /// <summary>翻译中文文案；词典没有条目时原样返回。</summary>
    public static string T(string chinese)
        => IsEnglish && LocalizationStrings.En.TryGetValue(chinese, out var english) ? english : chinese;

    /// <summary>直接给定两种语言（用于拼装类的短标签）。</summary>
    public static string T(string chinese, string english) => IsEnglish ? english : chinese;

    /// <summary>格式化翻译：模板使用 {0} {1} 占位符（与翻译表一致）。</summary>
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

    /// <summary>立即把当前语言应用到整个可视树（切换语言/页签内容加载后调用）。</summary>
    public static void Apply(FrameworkElement? root)
    {
        if (root is null) return;
        Walk(root);
    }

    private static void Walk(DependencyObject node)
    {
        Translate(node);

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
    }

    private static string? Localize(object key, Dictionary<object, string> store, string? current)
    {
        if (string.IsNullOrEmpty(current)) return current;

        if (IsEnglish)
        {
            if (LocalizationStrings.En.TryGetValue(current!, out var english) &&
                !string.Equals(english, current, StringComparison.Ordinal))
            {
                store[key] = current!;
                return english;
            }
            return current;
        }

        // 切回中文：只有当前值仍是当初翻译出的英文时才恢复，避免覆盖运行期新文案
        if (store.TryGetValue(key, out var original) &&
            LocalizationStrings.En.TryGetValue(original, out var translated) &&
            string.Equals(current, translated, StringComparison.Ordinal))
        {
            return original;
        }
        return current;
    }

    private static void Translate(DependencyObject node)
    {
        switch (node)
        {
            case TextBlock textBlock when !string.IsNullOrEmpty(textBlock.Text):
                {
                    var localized = Localize(node, TextOriginals, textBlock.Text);
                    if (localized is not null && localized != textBlock.Text) textBlock.Text = localized;
                    break;
                }

            case TabViewItem tab when tab.Header is string header:
                {
                    var localized = Localize(node, TextOriginals, header);
                    if (localized is not null && localized != header) tab.Header = localized;
                    break;
                }

            case ComboBoxItem item when item.Content is string content:
                {
                    var localized = Localize(node, TextOriginals, content);
                    if (localized is not null && localized != content) item.Content = localized;
                    break;
                }

            case ToggleSwitch toggle:
                {
                    if (toggle.OnContent is string on)
                    {
                        var localized = Localize(node, OnOriginals, on);
                        if (localized is not null && localized != on) toggle.OnContent = localized;
                    }
                    if (toggle.OffContent is string off)
                    {
                        var localized = Localize(node, OffOriginals, off);
                        if (localized is not null && localized != off) toggle.OffContent = localized;
                    }
                    break;
                }

            case TextBox box when !string.IsNullOrEmpty(box.PlaceholderText):
                {
                    var localized = Localize(node, TextOriginals, box.PlaceholderText);
                    if (localized is not null && localized != box.PlaceholderText) box.PlaceholderText = localized;
                    break;
                }

            case ContentControl control when control.Content is string content:
                {
                    var localized = Localize(node, TextOriginals, content);
                    if (localized is not null && localized != content) control.Content = localized;
                    break;
                }
        }

        if (ToolTipService.GetToolTip(node) is string tooltip && !string.IsNullOrEmpty(tooltip))
        {
            var localized = Localize(node, TipOriginals, tooltip);
            if (localized is not null && localized != tooltip) ToolTipService.SetToolTip(node, localized);
        }
    }
}
