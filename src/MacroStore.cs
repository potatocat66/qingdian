using System.Text.Json;

namespace WinuiClicker;

/// <summary>宏动作类型（与常见连点器的动作类型对齐）。</summary>
public enum MacroActionKind
{
    Unknown,
    MouseClick,
    Wait,
    KeyPress,
    MouseScroll,
    FindColor,
    FindImage,
    ExecuteMacro,

    // === 脚本语言（v2）控制流与变量 ===
    SetVariable,
    If,
    ElseIf,
    Else,
    EndBlock,
    While,
    Loop,
    For,
    Break,
    Continue,
    Log,
}

/// <summary>找不到目标时的处理方式。</summary>
public enum NotFoundBehavior
{
    Stop,
    SkipStep,
    EndRound,
}

/// <summary>搜索区域（缺省为全屏）。</summary>
public sealed class SearchScope
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>一个宏动作。</summary>
public sealed class MacroAction
{
    public MacroActionKind Kind { get; set; }
    public int Order { get; set; }
    public string Note { get; set; } = string.Empty;

    // MouseClick
    public int X { get; set; }
    public int Y { get; set; }
    public string Operation { get; set; } = "Click";

    /// <summary>Absolute = 使用 X/Y 坐标；Current = 在光标当前位置操作（脚本里的裸 click）。</summary>
    public string PositionMode { get; set; } = "Absolute";

    // Wait
    public double WaitSeconds { get; set; }

    // KeyPress
    public uint VirtualKey { get; set; }
    public uint Modifiers { get; set; }

    // MouseScroll
    public string Direction { get; set; } = "Down";
    public int Notches { get; set; } = 1;

    // FindColor
    public string TargetColor { get; set; } = "#FFFFFF";
    public int Tolerance { get; set; } = 5;
    public int TimeoutMs { get; set; } = 30000;

    // FindImage
    public string ImagePath { get; set; } = string.Empty;
    public double MatchThreshold { get; set; } = 0.8;
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }

    // ExecuteMacro
    public string TargetMacroId { get; set; } = string.Empty;
    public string TargetMacroName { get; set; } = string.Empty;
    public string TransferMode { get; set; } = "Call";

    // 脚本语言 v2：变量 / 表达式 / 参数
    /// <summary>条件或赋值表达式文本（if/elif/while/set/log）。</summary>
    public string Expression { get; set; } = string.Empty;
    /// <summary>变量名（set / for）。</summary>
    public string VarName { get; set; } = string.Empty;
    /// <summary>参数表达式（click 的 x/y、wait 秒数、loop 次数、for 起点）。</summary>
    public string ParamA { get; set; } = string.Empty;
    public string ParamB { get; set; } = string.Empty;
    public string ParamC { get; set; } = string.Empty;

    public SearchScope Scope { get; set; } = new();

    /// <summary>原始 JSON（保存时用来保留未建模字段）。</summary>
    public System.Text.Json.Nodes.JsonObject? Source { get; set; }
    public NotFoundBehavior NotFound { get; set; } = NotFoundBehavior.Stop;

    public MouseButton ToMouseButton() => Operation switch
    {
        "RightClick" => MouseButton.Right,
        "MiddleClick" => MouseButton.Middle,
        _ => MouseButton.Left,
    };

    public string Describe() => Kind switch
    {
        MacroActionKind.MouseClick => Operation switch
        {
            "MoveTo" => $"移动到 ({X},{Y})",
            _ when string.Equals(PositionMode, "Current", StringComparison.OrdinalIgnoreCase) => $"点击 当前位置 {Operation}",
            _ => $"点击 ({X},{Y}) {Operation}",
        },
        MacroActionKind.Wait => $"等待 {WaitSeconds:0.##} 秒",
        MacroActionKind.KeyPress => $"按键 0x{VirtualKey:X2}",
        MacroActionKind.MouseScroll => $"滚轮 {Direction} ×{Notches}",
        MacroActionKind.FindColor => string.Equals(Operation, "None", StringComparison.OrdinalIgnoreCase) ? $"找色探测 {TargetColor} ±{Tolerance}" : $"找色 {TargetColor} ±{Tolerance} → {Operation}",
        MacroActionKind.FindImage => string.Equals(Operation, "None", StringComparison.OrdinalIgnoreCase) ? $"找图探测 {System.IO.Path.GetFileName(ImagePath)}" : $"找图 {System.IO.Path.GetFileName(ImagePath)} → {Operation}",
        MacroActionKind.ExecuteMacro => $"执行宏 {TargetMacroName} ({TransferMode})",
        MacroActionKind.SetVariable => $"设置 {VarName} = {Expression}",
        MacroActionKind.If => $"如果 {Expression}",
        MacroActionKind.ElseIf => $"否则如果 {Expression}",
        MacroActionKind.Else => "否则",
        MacroActionKind.EndBlock => "结束",
        MacroActionKind.While => $"当 {Expression}",
        MacroActionKind.Loop => $"循环 {Expression} 次",
        MacroActionKind.For => $"对于 {VarName} = {ParamA} 到 {ParamB}" + (string.IsNullOrWhiteSpace(ParamC) ? string.Empty : $" 步长 {ParamC}"),
        MacroActionKind.Break => "跳出循环",
        MacroActionKind.Continue => "继续下一次",
        MacroActionKind.Log => $"日志 {Expression}",
        _ => "未知动作",
    };
}

/// <summary>一个宏。</summary>
public sealed class MacroInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = "(未命名)";
    public string FilePath { get; set; } = string.Empty;
    public int IntervalMs { get; set; } = 100;
    public bool LoopEnabled { get; set; }
    public int LoopCount { get; set; }
    public List<MacroAction> Actions { get; set; } = new();

    // 每个宏独立的连点配置（选中该宏时套用到「鼠标连点」页）
    public string ClickMode { get; set; } = "Single";
    public int ClickIntervalMs { get; set; } = 100;
    public int ClickDoubleGapMs { get; set; } = 60;
    public int ClickHoldMs { get; set; } = 300;
    public int ClickBurstCount { get; set; } = 5;
    public int ClickBurstPauseMs { get; set; } = 1000;
    public int ClickJitterMs { get; set; }
    public int ClickJitterPx { get; set; }

    public string ClickPresetText
    {
        get
        {
            var mode = ClickMode switch
            {
                "Double" => $"双击 间隔 {ClickDoubleGapMs}ms",
                "Hold" => $"长按 {ClickHoldMs}ms",
                "Alternate" => "左右交替",
                "Burst" => $"连点 {ClickBurstCount} 次停 {ClickBurstPauseMs}ms",
                _ => "单点",
            };
            return $"点击配置：{mode} · 间隔 {ClickIntervalMs}ms"
                   + (ClickJitterMs > 0 || ClickJitterPx > 0 ? $" · 抖动 ±{ClickJitterMs}ms/±{ClickJitterPx}px" : string.Empty);
        }
    }

    public string Detail
    {
        get
        {
            var perSecond = IntervalMs > 0 ? Math.Round(1000d / IntervalMs, 1) : 0;
            var kinds = string.Join(" + ", Actions.Select(a => a.Kind).Distinct());
            return $"{Actions.Count} 个动作 · {IntervalMs} ms · 约 {perSecond} 次/秒 · {kinds}";
        }
    }
}

/// <summary>读取宏文件（兼容常见连点器的 Data/*.json）。</summary>
public static class MacroStore
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private const long MaxMacroFileBytes = 8L * 1024 * 1024;
    private const int MaxActionsPerMacro = 20000;

    public static List<MacroInfo> Load(string directory)
    {
        var result = new List<MacroInfo>();
        if (!Directory.Exists(directory)) return result;

        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                // 安全限制：超大文件直接忽略，避免一次性吃满内存
                var info = new FileInfo(file);
                if (info.Length > MaxMacroFileBytes)
                {
                    Log.Write($"[安全] 宏文件过大已跳过: {file} ({info.Length / 1024 / 1024} MB)");
                    continue;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(file), Options);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (!root.TryGetProperty("Actions", out _)) continue;

                var macro = new MacroInfo
                {
                    FilePath = file,
                    Name = GetString(root, "Name") ?? Path.GetFileNameWithoutExtension(file),
                    Id = GetString(root, "Id") ?? string.Empty,
                    LoopEnabled = GetBool(root, "LoopEnabled"),
                    LoopCount = GetInt(root, "LoopCount"),
                };

                var interval = GetInt(root, "LoopIntervalMs");
                if (interval > 0) macro.IntervalMs = Math.Max(1, interval);

                // 每个宏独立的连点配置（旧文件没有就用默认值）
                var mode = GetString(root, "ClickMode");
                if (!string.IsNullOrWhiteSpace(mode)) macro.ClickMode = mode!;
                if (Has(root, "ClickIntervalMs")) macro.ClickIntervalMs = Math.Max(1, GetInt(root, "ClickIntervalMs"));
                if (Has(root, "ClickDoubleGapMs")) macro.ClickDoubleGapMs = Math.Max(10, GetInt(root, "ClickDoubleGapMs"));
                if (Has(root, "ClickHoldMs")) macro.ClickHoldMs = Math.Max(20, GetInt(root, "ClickHoldMs"));
                if (Has(root, "ClickBurstCount")) macro.ClickBurstCount = Math.Max(1, GetInt(root, "ClickBurstCount"));
                if (Has(root, "ClickBurstPauseMs")) macro.ClickBurstPauseMs = Math.Max(50, GetInt(root, "ClickBurstPauseMs"));
                if (Has(root, "ClickJitterMs")) macro.ClickJitterMs = Math.Max(0, GetInt(root, "ClickJitterMs"));
                if (Has(root, "ClickJitterPx")) macro.ClickJitterPx = Math.Max(0, GetInt(root, "ClickJitterPx"));

                if (root.TryGetProperty("Actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
                {
                    foreach (var action in actions.EnumerateArray())
                    {
                        if (macro.Actions.Count >= MaxActionsPerMacro)
                        {
                            Log.Write($"[安全] 宏动作超过上限 {MaxActionsPerMacro}，已截断: {file}");
                            break;
                        }

                        if (action.ValueKind != JsonValueKind.Object) continue;
                        var parsed = ParseAction(action);
                        if (parsed is not null) macro.Actions.Add(parsed);
                    }
                }

                result.Add(macro);
            }
            catch
            {
                // 单个文件出错不影响其它宏
            }
        }

        return result.OrderBy(m => m.Name, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>只把连点配置写回宏文件，保留其它字段。</summary>
    public static void SaveClickPreset(MacroInfo macro)
    {
        try
        {
            if (string.IsNullOrEmpty(macro.FilePath) || !File.Exists(macro.FilePath)) return;

            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(macro.FilePath))
                       as System.Text.Json.Nodes.JsonObject;
            if (node is null) return;

            node["ClickMode"] = macro.ClickMode;
            node["ClickIntervalMs"] = macro.ClickIntervalMs;
            node["ClickDoubleGapMs"] = macro.ClickDoubleGapMs;
            node["ClickHoldMs"] = macro.ClickHoldMs;
            node["ClickBurstCount"] = macro.ClickBurstCount;
            node["ClickBurstPauseMs"] = macro.ClickBurstPauseMs;
            node["ClickJitterMs"] = macro.ClickJitterMs;
            node["ClickJitterPx"] = macro.ClickJitterPx;

            File.WriteAllText(macro.FilePath,
                node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Write("保存宏点击配置失败: " + ex.Message);
        }
    }

    private static MacroAction? ParseAction(JsonElement element)    {
        var typeName = GetString(element, "Type") ?? string.Empty;
        var kind = typeName switch
        {
            "MouseClick" => MacroActionKind.MouseClick,
            "Wait" => MacroActionKind.Wait,
            "KeyPress" => MacroActionKind.KeyPress,
            "MouseScroll" => MacroActionKind.MouseScroll,
            "FindColor" => MacroActionKind.FindColor,
            "FindImage" => MacroActionKind.FindImage,
            "ExecuteMacro" => MacroActionKind.ExecuteMacro,
            "SetVariable" => MacroActionKind.SetVariable,
            "If" => MacroActionKind.If,
            "ElseIf" => MacroActionKind.ElseIf,
            "Else" => MacroActionKind.Else,
            "EndBlock" => MacroActionKind.EndBlock,
            "While" => MacroActionKind.While,
            "Loop" => MacroActionKind.Loop,
            "For" => MacroActionKind.For,
            "Break" => MacroActionKind.Break,
            "Continue" => MacroActionKind.Continue,
            "Log" => MacroActionKind.Log,
            _ => MacroActionKind.Unknown,
        };
        if (kind == MacroActionKind.Unknown) return null;

        var action = new MacroAction
        {
            Kind = kind,
            Order = GetInt(element, "Order"),
            Note = GetString(element, "Note") ?? string.Empty,
            X = GetInt(element, "X"),
            Y = GetInt(element, "Y"),
            Operation = GetString(element, "Operation") ?? "Click",
            PositionMode = GetString(element, "PositionMode") ?? "Absolute",
            WaitSeconds = GetDouble(element, "WaitSeconds"),
            VirtualKey = (uint)GetInt(element, "VirtualKey"),
            Modifiers = (uint)GetInt(element, "Modifiers"),
            Direction = GetString(element, "Direction") ?? "Down",
            Notches = Math.Max(1, GetInt(element, "Notches")),
            TargetColor = GetString(element, "TargetColor") ?? "#FFFFFF",
            Tolerance = GetInt(element, "Tolerance"),
            ImagePath = GetString(element, "ImagePath") ?? string.Empty,
            MatchThreshold = GetDouble(element, "MatchThreshold"),
            OffsetX = GetInt(element, "OffsetX"),
            OffsetY = GetInt(element, "OffsetY"),
            TargetMacroId = GetString(element, "TargetMacroId") ?? string.Empty,
            TargetMacroName = GetString(element, "TargetMacroName") ?? string.Empty,
            TransferMode = GetString(element, "Mode") ?? "Call",
            Expression = GetString(element, "Expression") ?? string.Empty,
            VarName = GetString(element, "VarName") ?? string.Empty,
            ParamA = GetString(element, "ParamA") ?? string.Empty,
            ParamB = GetString(element, "ParamB") ?? string.Empty,
            ParamC = GetString(element, "ParamC") ?? string.Empty,
        };

        var timeout = GetInt(element, "TimeoutMs");
        if (timeout > 0) action.TimeoutMs = timeout;
        if (action.MatchThreshold <= 0) action.MatchThreshold = 0.8;
        if (action.Tolerance <= 0) action.Tolerance = 5;

        var behavior = GetString(element, "NotFoundBehavior");
        action.NotFound = behavior switch
        {
            "SkipStep" => NotFoundBehavior.SkipStep,
            "EndRound" => NotFoundBehavior.EndRound,
            _ => NotFoundBehavior.Stop,
        };

        if (element.TryGetProperty("SearchScope", out var scope) && scope.ValueKind == JsonValueKind.Object)
        {
            action.Scope = new SearchScope
            {
                X = GetInt(scope, "X"),
                Y = GetInt(scope, "Y"),
                Width = GetInt(scope, "Width"),
                Height = GetInt(scope, "Height"),
            };
        }

        action.Source = System.Text.Json.Nodes.JsonNode.Parse(element.GetRawText()) as System.Text.Json.Nodes.JsonObject;
        return action;
    }

    private static string? GetString(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            return property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.ToString(),
                _ => null,
            };
        }
        return null;
    }

    private static bool Has(JsonElement element, string name)
        => element.EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool GetBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int GetInt(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var number)) return number;
            if (property.Value.ValueKind == JsonValueKind.String && int.TryParse(property.Value.GetString(), out var parsed)) return parsed;
        }
        return 0;
    }

    private static double GetDouble(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDouble(out var number)) return number;
            if (property.Value.ValueKind == JsonValueKind.String && double.TryParse(property.Value.GetString(), out var parsed)) return parsed;
        }
        return 0;
    }
}



