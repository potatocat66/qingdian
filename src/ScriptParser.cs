using System.Globalization;
using System.Text;

namespace WinuiClicker;

/// <summary>
/// 轻点脚本语言 v2：把文字脚本编译成宏动作（带控制流标记），或把动作导出成脚本。
///
/// 命令（中英文均可）：
///   # 注释 / // 注释
///   wait 0.5                    等待 0.5
///   click [x y] [left|right|middle]   点击 100 200 左
///   move x y                    移动 100 200
///   key ctrl+shift+s            按键 ctrl+shift+s
///   scroll up|down [n]          滚轮 上 3
///   log 表达式                   日志 "hello"
///   set x = 表达式               设置 x = 1 + 2
///   if / elif / else … end      如果 … 否则如果 … 否则 … 结束
///   while … end                 当 x < 10 … 结束
///   for i = 1 to 10 [step 2] … end   对于 i = 1 到 10 … 结束
///   loop 5 … end                循环 5 … 结束
///   break / continue            跳出 / 继续
///
/// 表达式：数字、字符串、变量、+ - * / %、比较、&amp;&amp; || !、括号、函数
///   random(a,b) randomf(a,b) abs min max round floor ceil sqrt pow
///   len upper lower contains str num
///   内置变量：mouse_x mouse_y screen_w screen_h now tick count
/// </summary>
public static class ScriptParser
{
    private const int MaxActions = 20000;
    private const int MaxDepth = 16;
    private const int MaxScriptChars = 200_000;

    public sealed record Result(List<MacroAction> Actions, List<string> Errors)
    {
        public bool Ok => Errors.Count == 0;
    }

    private sealed record Line(int Number, string Text);

    private enum BlockEnd
    {
        Eof,
        End,
        Elif,
        Else,
    }

    public static Result Parse(string text)
    {
        var errors = new List<string>();
        var actions = new List<MacroAction>();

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
        var end = CompileBlock(lines, ref index, 0, 0, actions, errors);

        if (end is BlockEnd.Elif or BlockEnd.Else)
        {
            errors.Add($"第 {lines[index].Number} 行：elif/else 没有对应的 if");
        }
        else if (end == BlockEnd.End)
        {
            errors.Add($"多余的 end（没有任何 if/while/loop/for 与之配对）");
        }

        if (actions.Count > MaxActions)
        {
            errors.Add($"动作数量 {actions.Count} 超过上限 {MaxActions}，请减少嵌套或循环");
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

    private static BlockEnd CompileBlock(List<Line> lines, ref int index, int depth, int loopDepth,
        List<MacroAction> output, List<string> errors)
    {
        while (index < lines.Count)
        {
            var line = lines[index];
            var (head, rest) = SplitHead(line.Text);
            var keyword = head.ToLowerInvariant();

            if (keyword is "end" or "结束")
            {
                index++;
                return BlockEnd.End;
            }

            if (keyword is "elif" or "否则如果")
            {
                return BlockEnd.Elif;
            }

            if (keyword is "else" or "否则")
            {
                return BlockEnd.Else;
            }

            if (depth >= MaxDepth)
            {
                errors.Add($"第 {line.Number} 行：嵌套层级超过 {MaxDepth}");
                index++;
                continue;
            }

            switch (keyword)
            {
                case "wait":
                case "等待":
                    {
                        var expr = rest.Trim();
                        if (!RequireExpression(expr, line, errors)) { index++; break; }
                        var action = new MacroAction
                        {
                            Kind = MacroActionKind.Wait,
                            ParamA = expr,
                            WaitSeconds = TryLiteralNumber(expr, out var seconds) ? seconds : 0,
                        };
                        output.Add(action);
                        index++;
                        break;
                    }

                case "click":
                case "点击":
                    {
                        var args = SplitArgs(rest);
                        var action = new MacroAction { Kind = MacroActionKind.MouseClick, Operation = "Click", PositionMode = "Current" };

                        if (args.Count >= 2 && !IsButtonWord(args[0]) && !IsButtonWord(args[1]))
                        {
                            action.ParamA = args[0];
                            action.ParamB = args[1];
                            action.PositionMode = "Absolute";
                            if (TryLiteralNumber(args[0], out var px)) action.X = (int)Math.Round(px);
                            if (TryLiteralNumber(args[1], out var py)) action.Y = (int)Math.Round(py);
                            args.RemoveRange(0, 2);
                        }
                        else if (args.Count == 2 && IsButtonWord(args[1]))
                        {
                            args.RemoveAt(0);   // click left
                        }

                        if (args.Count > 0)
                        {
                            var op = ParseButton(args[0]);
                            if (op is null)
                            {
                                errors.Add($"第 {line.Number} 行：未知的鼠标键 {args[0]}");
                                index++;
                                break;
                            }
                            action.Operation = op;
                        }

                        output.Add(action);
                        index++;
                        break;
                    }

                case "move":
                case "移动":
                    {
                        var args = SplitArgs(rest);
                        if (args.Count < 2)
                        {
                            errors.Add($"第 {line.Number} 行：move 需要 x y 两个坐标");
                            index++;
                            break;
                        }

                        var action = new MacroAction
                        {
                            Kind = MacroActionKind.MouseClick,
                            Operation = "MoveTo",
                            PositionMode = "Absolute",
                            ParamA = args[0],
                            ParamB = args[1],
                        };
                        if (TryLiteralNumber(args[0], out var mx)) action.X = (int)Math.Round(mx);
                        if (TryLiteralNumber(args[1], out var my)) action.Y = (int)Math.Round(my);
                        output.Add(action);
                        index++;
                        break;
                    }

                case "key":
                case "按键":
                    {
                        if (string.IsNullOrWhiteSpace(rest) || !TryParseKeyCombo(rest.Trim(), out var vk, out var modifiers))
                        {
                            errors.Add($"第 {line.Number} 行：无法识别的按键 {(string.IsNullOrWhiteSpace(rest) ? "(空)" : rest)}");
                            index++;
                            break;
                        }
                        output.Add(new MacroAction { Kind = MacroActionKind.KeyPress, VirtualKey = vk, Modifiers = modifiers });
                        index++;
                        break;
                    }

                case "scroll":
                case "滚轮":
                    {
                        var args = SplitArgs(rest);
                        var direction = args.Count > 0 ? args[0].ToLowerInvariant() : "down";
                        var up = direction is "up" or "上" or "↑";
                        var down = direction is "down" or "下" or "↓";
                        if (!up && !down)
                        {
                            errors.Add($"第 {line.Number} 行：滚轮方向只能是 up/down（上/下）");
                            index++;
                            break;
                        }

                        var countExpr = args.Count > 1 ? args[1] : "1";
                        if (!RequireExpression(countExpr, line, errors)) { index++; break; }

                        var action = new MacroAction
                        {
                            Kind = MacroActionKind.MouseScroll,
                            Direction = up ? "Up" : "Down",
                            Notches = 1,
                            ParamC = countExpr,
                        };
                        if (TryLiteralNumber(countExpr, out var notches)) action.Notches = Math.Clamp((int)Math.Round(notches), 1, 100);
                        output.Add(action);
                        index++;
                        break;
                    }

                case "log":
                case "日志":
                case "print":
                    {
                        var expr = rest.Trim();
                        if (!RequireExpression(expr, line, errors)) { index++; break; }
                        output.Add(new MacroAction { Kind = MacroActionKind.Log, Expression = expr });
                        index++;
                        break;
                    }

                case "set":
                case "设置":
                case "var":
                case "变量":
                    {
                        var parsed = ParseAssignment(rest, line, errors);
                        if (parsed is not null) output.Add(parsed);
                        index++;
                        break;
                    }

                case "if":
                case "如果":
                    {
                        var expr = rest.Trim();
                        if (!RequireExpression(expr, line, errors)) { index++; break; }
                        output.Add(new MacroAction { Kind = MacroActionKind.If, Expression = expr });
                        index++;

                        var branch = CompileBlock(lines, ref index, depth + 1, loopDepth, output, errors);
                        while (branch == BlockEnd.Elif)
                        {
                            var branchLine = lines[index];
                            var (_, branchRest) = SplitHead(branchLine.Text);
                            if (!RequireExpression(branchRest.Trim(), branchLine, errors)) { index++; break; }
                            output.Add(new MacroAction { Kind = MacroActionKind.ElseIf, Expression = branchRest.Trim() });
                            index++;
                            branch = CompileBlock(lines, ref index, depth + 1, loopDepth, output, errors);
                        }

                        if (branch == BlockEnd.Else)
                        {
                            output.Add(new MacroAction { Kind = MacroActionKind.Else });
                            index++;
                            branch = CompileBlock(lines, ref index, depth + 1, loopDepth, output, errors);
                        }

                        if (branch != BlockEnd.End)
                        {
                            errors.Add($"第 {line.Number} 行：if 缺少对应的 end");
                        }
                        else
                        {
                            output.Add(new MacroAction { Kind = MacroActionKind.EndBlock });
                        }
                        break;
                    }

                case "while":
                case "当":
                    {
                        var expr = rest.Trim();
                        if (!RequireExpression(expr, line, errors)) { index++; break; }
                        output.Add(new MacroAction { Kind = MacroActionKind.While, Expression = expr });
                        index++;
                        var branch = CompileBlock(lines, ref index, depth + 1, loopDepth + 1, output, errors);
                        if (branch != BlockEnd.End)
                        {
                            errors.Add($"第 {line.Number} 行：while 缺少对应的 end");
                            break;
                        }
                        output.Add(new MacroAction { Kind = MacroActionKind.EndBlock });
                        break;
                    }

                case "loop":
                case "循环":
                    {
                        var expr = rest.Trim();
                        if (!RequireExpression(expr, line, errors)) { index++; break; }
                        if (TryLiteralNumber(expr, out var literal) && (literal < 0 || literal > 10_000_000))
                        {
                            errors.Add($"第 {line.Number} 行：loop 次数必须在 0 ~ 10000000 之间");
                            index++;
                            break;
                        }
                        output.Add(new MacroAction { Kind = MacroActionKind.Loop, Expression = expr });
                        index++;
                        var branch = CompileBlock(lines, ref index, depth + 1, loopDepth + 1, output, errors);
                        if (branch != BlockEnd.End)
                        {
                            errors.Add($"第 {line.Number} 行：loop 缺少对应的 end");
                            break;
                        }
                        output.Add(new MacroAction { Kind = MacroActionKind.EndBlock });
                        break;
                    }

                case "for":
                case "对于":
                    {
                        var forAction = ParseFor(rest, line, errors);
                        if (forAction is null) { index++; break; }
                        output.Add(forAction);
                        index++;
                        var branch = CompileBlock(lines, ref index, depth + 1, loopDepth + 1, output, errors);
                        if (branch != BlockEnd.End)
                        {
                            errors.Add($"第 {line.Number} 行：for 缺少对应的 end");
                            break;
                        }
                        output.Add(new MacroAction { Kind = MacroActionKind.EndBlock });
                        break;
                    }

                case "break":
                case "跳出":
                    {
                        if (loopDepth == 0)
                        {
                            errors.Add($"第 {line.Number} 行：break 只能用在循环里");
                        }
                        else
                        {
                            output.Add(new MacroAction { Kind = MacroActionKind.Break });
                        }
                        index++;
                        break;
                    }

                case "continue":
                case "继续":
                    {
                        if (loopDepth == 0)
                        {
                            errors.Add($"第 {line.Number} 行：continue 只能用在循环里");
                        }
                        else
                        {
                            output.Add(new MacroAction { Kind = MacroActionKind.Continue });
                        }
                        index++;
                        break;
                    }

                case "findcolor":
                case "找色":
                    {
                        var args = SplitArgs(rest);
                        if (args.Count < 1 || !IsHexColor(Unquote(args[0])))
                        {
                            errors.Add($"第 {line.Number} 行：findcolor 需要颜色，如 #FF0000");
                            index++;
                            break;
                        }
                        var action = new MacroAction
                        {
                            Kind = MacroActionKind.FindColor,
                            TargetColor = Unquote(args[0]),
                            Tolerance = 5,
                            TimeoutMs = 1000,
                            Operation = "None",
                            NotFound = NotFoundBehavior.SkipStep,
                        };
                        if (args.Count > 1 && int.TryParse(args[1], out var tolerance)) action.Tolerance = Math.Clamp(tolerance, 0, 255);
                        if (args.Count > 2 && int.TryParse(args[2], out var timeout)) action.TimeoutMs = Math.Clamp(timeout, 50, 60000);
                        output.Add(action);
                        index++;
                        break;
                    }

                case "findimage":
                case "找图":
                    {
                        var args = SplitArgs(rest);
                        if (args.Count < 1)
                        {
                            errors.Add($"第 {line.Number} 行：findimage 需要图片路径");
                            index++;
                            break;
                        }
                        var action = new MacroAction
                        {
                            Kind = MacroActionKind.FindImage,
                            ImagePath = Unquote(args[0]),
                            MatchThreshold = 0.8,
                            Operation = "None",
                            NotFound = NotFoundBehavior.SkipStep,
                        };
                        if (args.Count > 1 && double.TryParse(args[1], System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var threshold))
                        {
                            action.MatchThreshold = Math.Clamp(threshold, 0.1, 1.0);
                        }
                        output.Add(action);
                        index++;
                        break;
                    }
                default:
                    errors.Add($"第 {line.Number} 行：未知命令「{head}」");
                    index++;
                    break;
            }
        }

        return BlockEnd.Eof;
    }

    private static MacroAction? ParseAssignment(string rest, Line line, List<string> errors)
    {
        var operators = new[] { "+=", "-=", "*=", "/=", "%=" };
        foreach (var op in operators)
        {
            var at = rest.IndexOf(op, StringComparison.Ordinal);
            if (at <= 0) continue;

            var name = rest[..at].Trim();
            var rhs = rest[(at + op.Length)..].Trim();
            if (!IsValidName(name))
            {
                errors.Add($"第 {line.Number} 行：变量名无效「{name}」");
                return null;
            }
            if (!RequireExpression(rhs, line, errors)) return null;

            // x += e 等价于 x = x + (e)
            var expression = $"{name} {op[0]} ({rhs})";
            return new MacroAction { Kind = MacroActionKind.SetVariable, VarName = name, Expression = expression };
        }

        var equals = rest.IndexOf('=');
        if (equals <= 0)
        {
            errors.Add($"第 {line.Number} 行：set 需要「变量名 = 表达式」");
            return null;
        }

        var variable = rest[..equals].Trim();
        var value = rest[(equals + 1)..].Trim();
        if (!IsValidName(variable))
        {
            errors.Add($"第 {line.Number} 行：变量名无效「{variable}」");
            return null;
        }
        if (!RequireExpression(value, line, errors)) return null;

        return new MacroAction { Kind = MacroActionKind.SetVariable, VarName = variable, Expression = value };
    }

    private static MacroAction? ParseFor(string rest, Line line, List<string> errors)
    {
        // for i = 1 to 10 [step 2]
        var equals = rest.IndexOf('=');
        if (equals <= 0)
        {
            errors.Add($"第 {line.Number} 行：for 需要「变量 = 起点 to 终点」");
            return null;
        }

        var name = rest[..equals].Trim();
        if (!IsValidName(name))
        {
            errors.Add($"第 {line.Number} 行：for 变量名无效「{name}」");
            return null;
        }

        var body = rest[(equals + 1)..].Trim();
        var toIndex = IndexOfWord(body, "to");
        var downIndex = IndexOfWord(body, "downto");
        var isDown = false;
        var split = toIndex;

        if (split < 0)
        {
            split = downIndex;
            isDown = true;
        }
        else if (downIndex >= 0 && downIndex < split)
        {
            split = downIndex;
            isDown = true;
        }

        if (split < 0)
        {
            errors.Add($"第 {line.Number} 行：for 缺少 to/downto");
            return null;
        }

        var separatorLength = isDown ? "downto".Length : "to".Length;
        var start = body[..split].Trim();
        var tail = body[(split + separatorLength)..].Trim();

        var stepExpr = isDown ? "-1" : "1";
        var stepIndex = IndexOfWord(tail, "step");
        if (stepIndex >= 0)
        {
            var explicitStep = tail[(stepIndex + "step".Length)..].Trim();
            tail = tail[..stepIndex].Trim();
            stepExpr = isDown ? $"(0 - ({explicitStep}))" : explicitStep;
            if (!RequireExpression(stepExpr, line, errors)) return null;
        }

        if (!RequireExpression(start, line, errors)) return null;
        if (!RequireExpression(tail, line, errors)) return null;

        return new MacroAction
        {
            Kind = MacroActionKind.For,
            VarName = name,
            ParamA = start,
            ParamB = tail,
            ParamC = stepExpr,
        };
    }

    private static int IndexOfWord(string text, string word)
    {
        var index = 0;
        while (index < text.Length)
        {
            var found = text.IndexOf(word, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return -1;
            var beforeOk = found == 0 || char.IsWhiteSpace(text[found - 1]);
            var after = found + word.Length;
            var afterOk = after >= text.Length || char.IsWhiteSpace(text[after]) || text[after] is '(';
            if (beforeOk && afterOk) return found;
            index = found + 1;
        }
        return -1;
    }

    private static bool RequireExpression(string expression, Line line, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            errors.Add($"第 {line.Number} 行：缺少表达式");
            return false;
        }

        if (!ScriptExpression.TryParse(expression, out _, out var error))
        {
            errors.Add($"第 {line.Number} 行：表达式错误（{error}）");
            return false;
        }
        return true;
    }

    private static bool IsValidName(string name)
        => !string.IsNullOrWhiteSpace(name) && name.All(c => char.IsLetterOrDigit(c) || c == '_' || c > 127);

    private static bool IsHexColor(string text)
        => text.Length == 7 && text[0] == '#' && text.Skip(1).All(c => Uri.IsHexDigit(c));

    private static string Unquote(string text)
        => text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0] ? text[1..^1] : text;

    private static bool IsButtonWord(string token)
        => ParseButton(token) is not null;

    private static (string Head, string RestText) SplitHead(string line)
    {
        var index = 0;
        while (index < line.Length && !char.IsWhiteSpace(line[index])) index++;
        var head = line[..index];
        var rest = index < line.Length ? line[(index + 1)..].Trim() : string.Empty;
        return (head, rest);
    }

    /// <summary>按空格切分参数，但保留括号内空白和引号字符串。</summary>
    internal static List<string> SplitArgs(string text)
    {
        var result = new List<string>();
        var builder = new StringBuilder();
        var depth = 0;
        var inQuote = '\0';

        foreach (var ch in text)
        {
            if (inQuote != '\0')
            {
                builder.Append(ch);
                if (ch == inQuote) inQuote = '\0';
                continue;
            }

            switch (ch)
            {
                case '"':
                case '\'':
                    inQuote = ch;
                    builder.Append(ch);
                    break;
                case '(':
                    depth++;
                    builder.Append(ch);
                    break;
                case ')':
                    depth = Math.Max(0, depth - 1);
                    builder.Append(ch);
                    break;
                case ' ' or '\t':
                    if (depth == 0)
                    {
                        if (builder.Length > 0) { result.Add(builder.ToString()); builder.Clear(); }
                    }
                    else
                    {
                        builder.Append(ch);
                    }
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        if (builder.Length > 0) result.Add(builder.ToString());
        return result;
    }

    private static bool TryLiteralNumber(string text, out double value)
    {
        value = 0;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static string? ParseButton(string token) => token.ToLowerInvariant() switch
    {
        "left" or "l" or "左" => "Click",
        "right" or "r" or "右" => "RightClick",
        "middle" or "m" or "中" => "MiddleClick",
        _ => null,
    };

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

    /// <summary>把动作列表导出成脚本文本（无法表达的动作以注释保留）。</summary>
    public static string Export(IEnumerable<MacroAction> actions)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# 轻点脚本 v2 · 支持：wait click move key scroll log set if/elif/else end while for loop break continue");
        builder.AppendLine("# 表达式可用变量与函数，例如 set x = random(10, 200)");
        builder.AppendLine("# 省略 click 的坐标表示在当前位置点击");

        var indent = 0;
        foreach (var action in actions)
        {
            switch (action.Kind)
            {
                case MacroActionKind.EndBlock:
                case MacroActionKind.ElseIf:
                case MacroActionKind.Else:
                    indent = Math.Max(0, indent - 1);
                    break;
            }

            var pad = new string(' ', indent * 2);
            switch (action.Kind)
            {
                case MacroActionKind.Wait:
                    builder.AppendLine(pad + $"wait {Param(action, action.ParamA, ScriptValue.FormatNumber(action.WaitSeconds))}");
                    break;

                case MacroActionKind.MouseClick:
                    {
                        if (string.Equals(action.Operation, "MoveTo", StringComparison.OrdinalIgnoreCase))
                        {
                            builder.AppendLine(pad + $"move {Param(action, action.ParamA, action.X.ToString(CultureInfo.InvariantCulture))} {Param(action, action.ParamB, action.Y.ToString(CultureInfo.InvariantCulture))}");
                            break;
                        }

                        var button = action.Operation switch
                        {
                            "RightClick" => "right",
                            "MiddleClick" => "middle",
                            _ => "left",
                        };

                        if (string.Equals(action.PositionMode, "Current", StringComparison.OrdinalIgnoreCase) &&
                            string.IsNullOrEmpty(action.ParamA))
                        {
                            builder.AppendLine(pad + $"click {button}");
                        }
                        else
                        {
                            builder.AppendLine(pad + $"click {Param(action, action.ParamA, action.X.ToString(CultureInfo.InvariantCulture))} {Param(action, action.ParamB, action.Y.ToString(CultureInfo.InvariantCulture))} {button}");
                        }
                        break;
                    }

                case MacroActionKind.KeyPress:
                    builder.AppendLine(pad + $"key {Combo(action.Modifiers, action.VirtualKey)}");
                    break;

                case MacroActionKind.MouseScroll:
                    {
                        var direction = string.Equals(action.Direction, "Up", StringComparison.OrdinalIgnoreCase) ? "up" : "down";
                        var countText = string.IsNullOrWhiteSpace(action.ParamC) ? action.Notches.ToString(CultureInfo.InvariantCulture) : action.ParamC;
                        builder.AppendLine(pad + $"scroll {direction} {countText}");
                        break;
                    }

                case MacroActionKind.SetVariable:
                    builder.AppendLine(pad + $"set {action.VarName} = {action.Expression}");
                    break;

                case MacroActionKind.Log:
                    builder.AppendLine(pad + $"log {action.Expression}");
                    break;

                case MacroActionKind.If:
                    builder.AppendLine(pad + $"if {action.Expression}");
                    indent++;
                    break;

                case MacroActionKind.ElseIf:
                    builder.AppendLine(pad + $"elif {action.Expression}");
                    indent++;
                    break;

                case MacroActionKind.Else:
                    builder.AppendLine(pad + "else");
                    indent++;
                    break;

                case MacroActionKind.While:
                    builder.AppendLine(pad + $"while {action.Expression}");
                    indent++;
                    break;

                case MacroActionKind.Loop:
                    builder.AppendLine(pad + $"loop {action.Expression}");
                    indent++;
                    break;

                case MacroActionKind.For:
                    {
                        var step = string.IsNullOrWhiteSpace(action.ParamC) || action.ParamC == "1" ? string.Empty : $" step {action.ParamC}";
                        builder.AppendLine(pad + $"for {action.VarName} = {action.ParamA} to {action.ParamB}{step}");
                        indent++;
                        break;
                    }

                case MacroActionKind.Break:
                    builder.AppendLine(pad + "break");
                    break;

                case MacroActionKind.Continue:
                    builder.AppendLine(pad + "continue");
                    break;

                case MacroActionKind.EndBlock:
                    builder.AppendLine(pad + "end");
                    break;

                case MacroActionKind.FindColor:
                    builder.AppendLine(pad + $"findcolor {action.TargetColor} {action.Tolerance} {action.TimeoutMs}");
                    break;

                case MacroActionKind.FindImage:
                    builder.AppendLine(pad + $"findimage \"{action.ImagePath}\" {action.MatchThreshold:0.##}");
                    break;

                default:
                    builder.AppendLine(pad + $"# 无法用脚本表达的动作：{action.Kind}（保留原动作，请用列表编辑）");
                    break;
            }
        }

        return builder.ToString();
    }

    private static string Param(MacroAction action, string expression, string fallback)
        => string.IsNullOrWhiteSpace(expression) ? fallback : expression;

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

