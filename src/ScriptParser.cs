using System.Globalization;
using System.Text;

namespace WinuiClicker;

/// <summary>
/// 简易脚本语言：把文字脚本编译成宏动作，或把动作导出成脚本。
///
/// 支持的命令（中英文均可）：
///   # 注释
///   wait 0.5            / 等待 0.5
///   click 100 200 left  / 点击 100 200 左      （省略坐标 = 当前位置）
///   move 100 200        / 移动 100 200
///   key ctrl+shift+s    / 按键 ctrl+shift+s    （也支持 空格 / 回车 / 0x41）
///   scroll up 3         / 滚轮 上 3
///   loop 5 ... end      / 循环 5 ... 结束
/// </summary>
public static class ScriptParser
{
    private const int MaxActions = 5000;
    private const int MaxLoopCount = 1000;
    private const int MaxDepth = 3;
    private const int MaxScriptChars = 200_000;

    public sealed record Result(List<MacroAction> Actions, List<string> Errors)
    {
        public bool Ok => Errors.Count == 0;
    }

    private sealed record Line(int Number, string Text);

    public static Result Parse(string text)
    {
        var errors = new List<string>();
        var actions = new List<MacroAction>();

        // 安全限制：脚本体积上限，避免粘贴超大文本卡死界面
        if (text is { Length: > MaxScriptChars })
        {
            errors.Add($"脚本过大（{text.Length} 字符，上限 {MaxScriptChars}）");
            return new Result(actions, errors);
        }

        var lines = new List<Line>();
        var raw = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < raw.Length; i++)
        {
            var line = StripComment(raw[i]).Trim();
            if (line.Length == 0) continue;
            lines.Add(new Line(i + 1, line));
        }

        var index = 0;
        _ = Compile(lines, ref index, 0, actions, errors);

        if (actions.Count > MaxActions)
        {
            errors.Add($"动作数量 {actions.Count} 超过上限 {MaxActions}，请减少循环次数");
        }

        for (var i = 0; i < actions.Count; i++) actions[i].Order = i;
        return new Result(actions, errors);
    }

    private static string StripComment(string line)
    {
        var hash = line.IndexOf('#');
        var slash = line.IndexOf("//", StringComparison.Ordinal);
        var cut = hash;
        if (slash >= 0 && (cut < 0 || slash < cut)) cut = slash;
        return cut >= 0 ? line[..cut] : line;
    }

    /// <summary>编译一段脚本；返回是否以 end 正常闭合（顶层返回 true）。</summary>
    private static bool Compile(List<Line> lines, ref int index, int depth, List<MacroAction> output, List<string> errors)
    {
        while (index < lines.Count)
        {
            var line = lines[index];
            var tokens = line.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var head = tokens[0].ToLowerInvariant();

            if (head is "end" or "结束")
            {
                if (depth == 0)
                {
                    errors.Add($"第 {line.Number} 行：多余的 end/结束");
                    index++;
                    continue;
                }

                index++;   // 吃掉配对的 end，交给上层
                return true;
            }

            if (head is "loop" or "循环")
            {
                if (!TryInt(tokens, 1, out var count) || count < 1 || count > MaxLoopCount)
                {
                    errors.Add($"第 {line.Number} 行：循环次数必须是 1~{MaxLoopCount}");
                    index++;
                    continue;
                }

                if (depth >= MaxDepth)
                {
                    errors.Add($"第 {line.Number} 行：循环嵌套不能超过 {MaxDepth} 层");
                    index++;
                    continue;
                }

                index++;
                var body = new List<MacroAction>();
                var closed = Compile(lines, ref index, depth + 1, body, errors);

                for (var i = 0; i < count && output.Count < MaxActions; i++)
                {
                    foreach (var action in body) output.Add(Clone(action));
                }

                if (!closed)
                {
                    errors.Add($"第 {line.Number} 行：循环缺少对应的 end/结束");
                    return false;
                }

                continue;
            }

            index++;

            switch (head)
            {
                case "wait":
                case "等待":
                    {
                        if (!TryDouble(tokens, 1, out var seconds) || seconds < 0 || seconds > 3600)
                        {
                            errors.Add($"第 {line.Number} 行：wait 需要一个 0~3600 的秒数");
                            break;
                        }
                        output.Add(new MacroAction { Kind = MacroActionKind.Wait, WaitSeconds = Math.Round(seconds, 3) });
                        break;
                    }

                case "click":
                case "点击":
                    {
                        var action = new MacroAction { Kind = MacroActionKind.MouseClick, Operation = "Click" };
                        var args = tokens.Skip(1).ToList();
                        if (args.Count >= 2 && int.TryParse(args[0], out var x) && int.TryParse(args[1], out var y))
                        {
                            action.X = x;
                            action.Y = y;
                            action.PositionMode = "Absolute";
                            args.RemoveRange(0, 2);
                        }
                        else
                        {
                            action.PositionMode = "Current";
                        }

                        if (args.Count > 0)
                        {
                            var op = ParseButton(args[0]);
                            if (op is null)
                            {
                                errors.Add($"第 {line.Number} 行：未知的鼠标键 {args[0]}");
                                break;
                            }
                            action.Operation = op;
                        }

                        output.Add(action);
                        break;
                    }

                case "move":
                case "移动":
                    {
                        if (!TryInt(tokens, 1, out var x) || !TryInt(tokens, 2, out var y))
                        {
                            errors.Add($"第 {line.Number} 行：move 需要 x y 两个坐标");
                            break;
                        }
                        output.Add(new MacroAction
                        {
                            Kind = MacroActionKind.MouseClick,
                            Operation = "MoveTo",
                            PositionMode = "Absolute",
                            X = x,
                            Y = y,
                        });
                        break;
                    }

                case "key":
                case "按键":
                    {
                        if (tokens.Length < 2 || !TryParseKeyCombo(tokens[1], out var vk, out var modifiers))
                        {
                            errors.Add($"第 {line.Number} 行：无法识别的按键 {(tokens.Length > 1 ? tokens[1] : "(空)")}");
                            break;
                        }
                        output.Add(new MacroAction
                        {
                            Kind = MacroActionKind.KeyPress,
                            VirtualKey = vk,
                            Modifiers = modifiers,
                        });
                        break;
                    }

                case "scroll":
                case "滚轮":
                    {
                        var direction = tokens.Length > 1 ? tokens[1].ToLowerInvariant() : "down";
                        var up = direction is "up" or "上" or "↑";
                        var down = direction is "down" or "下" or "↓";
                        if (!up && !down)
                        {
                            errors.Add($"第 {line.Number} 行：滚轮方向只能是 up/down（上/下）");
                            break;
                        }
                        var notches = 1;
                        if (tokens.Length > 2 && (!int.TryParse(tokens[2], out notches) || notches < 1 || notches > 20))
                        {
                            errors.Add($"第 {line.Number} 行：滚轮次数必须是 1~20");
                            break;
                        }
                        output.Add(new MacroAction
                        {
                            Kind = MacroActionKind.MouseScroll,
                            Direction = up ? "Up" : "Down",
                            Notches = notches,
                        });
                        break;
                    }

                default:
                    errors.Add($"第 {line.Number} 行：未知命令「{tokens[0]}」");
                    break;
            }
        }

        // 顶层走到结尾是正常的；嵌套层没遇到 end 返回 false，交给上层报错
        return depth == 0;
    }

    private static MacroAction Clone(MacroAction source) => new()
    {
        Kind = source.Kind,
        Note = source.Note,
        X = source.X,
        Y = source.Y,
        Operation = source.Operation,
        PositionMode = source.PositionMode,
        WaitSeconds = source.WaitSeconds,
        VirtualKey = source.VirtualKey,
        Modifiers = source.Modifiers,
        Direction = source.Direction,
        Notches = source.Notches,
        TargetColor = source.TargetColor,
        Tolerance = source.Tolerance,
        TimeoutMs = source.TimeoutMs,
        ImagePath = source.ImagePath,
        MatchThreshold = source.MatchThreshold,
        OffsetX = source.OffsetX,
        OffsetY = source.OffsetY,
        TargetMacroId = source.TargetMacroId,
        TargetMacroName = source.TargetMacroName,
        TransferMode = source.TransferMode,
        NotFound = source.NotFound,
        Scope = new SearchScope
        {
            X = source.Scope.X,
            Y = source.Scope.Y,
            Width = source.Scope.Width,
            Height = source.Scope.Height,
        },
    };

    private static string? ParseButton(string token) => token.ToLowerInvariant() switch
    {
        "left" or "l" or "左" => "Click",
        "right" or "r" or "右" => "RightClick",
        "middle" or "m" or "中" => "MiddleClick",
        _ => null,
    };

    private static bool TryInt(string[] tokens, int index, out int value)
    {
        value = 0;
        return tokens.Length > index && int.TryParse(tokens[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryDouble(string[] tokens, int index, out double value)
    {
        value = 0;
        return tokens.Length > index &&
               double.TryParse(tokens[index], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = 0x20, ["空格"] = 0x20,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["回车"] = 0x0D,
        ["tab"] = 0x09, ["制表"] = 0x09,
        ["esc"] = 0x1B, ["escape"] = 0x1B, ["退出"] = 0x1B,
        ["backspace"] = 0x08, ["退格"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E, ["删除"] = 0x2E,
        ["insert"] = 0x2D, ["ins"] = 0x2D, ["插入"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21,
        ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["up"] = 0x26, ["上"] = 0x26,
        ["down"] = 0x28, ["下"] = 0x28,
        ["left"] = 0x25, ["左"] = 0x25,
        ["right"] = 0x27, ["右"] = 0x27,
        ["pause"] = 0x13, ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91,
        ["printscreen"] = 0x2C, ["win"] = 0x5B,
    };

    /// <summary>解析 ctrl+shift+s 这样的组合键。</summary>
    public static bool TryParseKeyCombo(string text, out uint virtualKey, out uint modifiers)
    {
        virtualKey = 0;
        modifiers = 0;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                case "控制":
                    modifiers |= 2;
                    break;
                case "alt":
                case "换挡":
                    modifiers |= 1;
                    break;
                case "shift":
                case "上档":
                    modifiers |= 4;
                    break;
                default:
                    return false;
            }
        }

        var key = parts[^1];
        if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(key[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) return false;
            virtualKey = code;
            return true;
        }

        if (NamedKeys.TryGetValue(key, out var named))
        {
            virtualKey = named;
            return true;
        }

        if (key.Length == 1)
        {
            var ch = char.ToUpperInvariant(key[0]);
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                virtualKey = ch;
                return true;
            }
        }

        if (key.Length is 2 or 3 && (key[0] == 'f' || key[0] == 'F') &&
            int.TryParse(key[1..], out var fn) && fn is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + fn - 1);
            return true;
        }

        return false;
    }

    /// <summary>把动作列表导出成脚本文本（不支持的动作以注释保留说明）。</summary>
    public static string Export(IEnumerable<MacroAction> actions)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# 每行一条命令，支持：wait / click / move / key / scroll / loop … end");
        builder.AppendLine("# 省略 click 的坐标表示在当前位置点击");

        foreach (var action in actions)
        {
            switch (action.Kind)
            {
                case MacroActionKind.Wait:
                    builder.AppendLine($"wait {action.WaitSeconds:0.###}");
                    break;

                case MacroActionKind.MouseClick:
                    {
                        if (string.Equals(action.Operation, "MoveTo", StringComparison.OrdinalIgnoreCase))
                        {
                            builder.AppendLine($"move {action.X} {action.Y}");
                            break;
                        }

                        var button = action.Operation switch
                        {
                            "RightClick" => "right",
                            "MiddleClick" => "middle",
                            _ => "left",
                        };
                        builder.AppendLine(string.Equals(action.PositionMode, "Current", StringComparison.OrdinalIgnoreCase)
                            ? $"click {button}"
                            : $"click {action.X} {action.Y} {button}");
                        break;
                    }

                case MacroActionKind.KeyPress:
                    builder.AppendLine($"key {Combo(action.Modifiers, action.VirtualKey)}");
                    break;

                case MacroActionKind.MouseScroll:
                    builder.AppendLine($"scroll {(string.Equals(action.Direction, "Up", StringComparison.OrdinalIgnoreCase) ? "up" : "down")} {Math.Max(1, action.Notches)}");
                    break;

                default:
                    builder.AppendLine($"# 无法用脚本表达的动作：{action.Kind}（保留原动作，请用列表编辑）");
                    break;
            }
        }

        return builder.ToString();
    }

    private static string Combo(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>();
        if ((modifiers & 2) != 0) parts.Add("ctrl");
        if ((modifiers & 1) != 0) parts.Add("alt");
        if ((modifiers & 4) != 0) parts.Add("shift");

        var name = HotkeyCatalog.NameOf(virtualKey);
        var ascii = name.Length > 0 && name.All(c => c < 128);
        parts.Add(ascii ? name : $"0x{virtualKey:X2}");
        return string.Join("+", parts);
    }
}
