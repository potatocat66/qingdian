using System.Globalization;
using System.Text;

namespace WinuiClicker;

// =====================================================================
// 脚本语言核心（v2）
//   - 变量：set/var，支持数字/文本/布尔
//   - 表达式：+ - * / % 比较 逻辑 括号 函数
//   - 控制流：if / elif / else / while / for / loop / break / continue
//   - 内置变量：mouse_x mouse_y screen_w screen_h now tick count
//   - 内置函数：random randomf abs min max round floor ceil sqrt pow
//               len upper lower contains str num
// =====================================================================

/// <summary>脚本值（数字 / 文本 / 布尔）。</summary>
public readonly struct ScriptValue : IEquatable<ScriptValue>
{
    public enum ValueType { Number, Text, Bool }

    public ValueType Type { get; }
    private readonly double _number;
    private readonly string? _text;
    private readonly bool _boolean;

    private ScriptValue(ValueType type, double number, string? text, bool boolean)
    {
        Type = type;
        _number = number;
        _text = text;
        _boolean = boolean;
    }

    public static ScriptValue Number(double value) => new(ValueType.Number, value, null, false);
    public static ScriptValue Text(string value) => new(ValueType.Text, 0, value ?? string.Empty, false);
    public static ScriptValue Bool(bool value) => new(ValueType.Bool, 0, null, value);

    public bool IsNumeric => Type is ValueType.Number or ValueType.Bool;

    public double AsNumber() => Type switch
    {
        ValueType.Number => _number,
        ValueType.Bool => _boolean ? 1 : 0,
        _ => double.TryParse(_text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0,
    };

    public string AsText() => Type switch
    {
        ValueType.Number => FormatNumber(_number),
        ValueType.Bool => _boolean ? "true" : "false",
        _ => _text ?? string.Empty,
    };

    public bool Truthy => Type switch
    {
        ValueType.Bool => _boolean,
        ValueType.Number => Math.Abs(_number) > double.Epsilon,
        _ => !string.IsNullOrEmpty(_text),
    };

    public int CompareTo(ScriptValue other)
    {
        if (IsNumeric && other.IsNumeric) return AsNumber().CompareTo(other.AsNumber());
        return string.CompareOrdinal(AsText(), other.AsText());
    }

    public bool Equals(ScriptValue other)
    {
        if (IsNumeric && other.IsNumeric) return Math.Abs(AsNumber() - other.AsNumber()) < 1e-9;
        return string.Equals(AsText(), other.AsText(), StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is ScriptValue other && Equals(other);
    public override int GetHashCode() => IsNumeric ? AsNumber().GetHashCode() : AsText().GetHashCode();
    public override string ToString() => AsText();

    public static string FormatNumber(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "0";
        if (Math.Abs(value - Math.Round(value)) < 1e-9 && Math.Abs(value) < 1e15)
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}

/// <summary>表达式 AST。</summary>
public abstract class ScriptExpr
{
    public abstract ScriptValue Eval(Func<string, ScriptValue> variable, Func<string, IReadOnlyList<ScriptValue>, ScriptValue> call);
}

internal sealed class LiteralExpr(ScriptValue value) : ScriptExpr
{
    public override ScriptValue Eval(Func<string, ScriptValue> _, Func<string, IReadOnlyList<ScriptValue>, ScriptValue> __) => value;
}

internal sealed class VariableExpr(string name) : ScriptExpr
{
    public override ScriptValue Eval(Func<string, ScriptValue> variable, Func<string, IReadOnlyList<ScriptValue>, ScriptValue> _)
        => variable(name);
}

internal sealed class UnaryExpr(string op, ScriptExpr operand) : ScriptExpr
{
    public override ScriptValue Eval(Func<string, ScriptValue> variable, Func<string, IReadOnlyList<ScriptValue>, ScriptValue> call)
    {
        var value = operand.Eval(variable, call);
        return op switch
        {
            "-" => ScriptValue.Number(-value.AsNumber()),
            "!" => ScriptValue.Bool(!value.Truthy),
            _ => value,
        };
    }
}

internal sealed class BinaryExpr(string op, ScriptExpr left, ScriptExpr right) : ScriptExpr
{
    public override ScriptValue Eval(Func<string, ScriptValue> variable, Func<string, IReadOnlyList<ScriptValue>, ScriptValue> call)
    {
        var a = left.Eval(variable, call);

        // 短路逻辑
        if (op == "&&") return ScriptValue.Bool(a.Truthy && right.Eval(variable, call).Truthy);
        if (op == "||") return ScriptValue.Bool(a.Truthy || right.Eval(variable, call).Truthy);

        var b = right.Eval(variable, call);
        switch (op)
        {
            case "+":
                if (a.Type == ScriptValue.ValueType.Text || b.Type == ScriptValue.ValueType.Text)
                    return ScriptValue.Text(a.AsText() + b.AsText());
                return ScriptValue.Number(a.AsNumber() + b.AsNumber());
            case "-": return ScriptValue.Number(a.AsNumber() - b.AsNumber());
            case "*": return ScriptValue.Number(a.AsNumber() * b.AsNumber());
            case "/":
                if (Math.Abs(b.AsNumber()) < 1e-12) throw new ScriptRuntimeException("除以 0");
                return ScriptValue.Number(a.AsNumber() / b.AsNumber());
            case "%":
                if (Math.Abs(b.AsNumber()) < 1e-12) throw new ScriptRuntimeException("除以 0");
                return ScriptValue.Number(a.AsNumber() % b.AsNumber());
            case "==": return ScriptValue.Bool(a.Equals(b));
            case "!=": return ScriptValue.Bool(!a.Equals(b));
            case "<": return ScriptValue.Bool(a.CompareTo(b) < 0);
            case "<=": return ScriptValue.Bool(a.CompareTo(b) <= 0);
            case ">": return ScriptValue.Bool(a.CompareTo(b) > 0);
            case ">=": return ScriptValue.Bool(a.CompareTo(b) >= 0);
            default: throw new ScriptRuntimeException($"未知运算符 {op}");
        }
    }
}

internal sealed class CallExpr(string name, List<ScriptExpr> args) : ScriptExpr
{
    public override ScriptValue Eval(Func<string, ScriptValue> variable, Func<string, IReadOnlyList<ScriptValue>, ScriptValue> call)
    {
        var values = new ScriptValue[args.Count];
        for (var i = 0; i < args.Count; i++) values[i] = args[i].Eval(variable, call);
        return call(name, values);
    }
}

/// <summary>脚本执行中可预期错误（显示给用户，不崩溃）。</summary>
public sealed class ScriptRuntimeException(string message) : Exception(message);

/// <summary>表达式解析器（递归下降）。</summary>
public static class ScriptExpression
{
    private static readonly Dictionary<string, ScriptExpr> Cache = new(StringComparer.Ordinal);

    public static bool TryParse(string text, out ScriptExpr? expression, out string? error)
    {
        expression = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "表达式为空";
            return false;
        }

        try
        {
            var parser = new Parser(text!);
            expression = parser.ParseExpression();
            parser.ExpectEnd();
            return true;
        }
        catch (ScriptRuntimeException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>解析并缓存（运行时高频调用）。</summary>
    public static ScriptExpr ParseCached(string text)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(text, out var cached)) return cached;
        }

        if (!TryParse(text, out var expr, out var error) || expr is null)
            throw new ScriptRuntimeException($"表达式错误「{text}」：{error}");

        lock (Cache)
        {
            if (Cache.Count > 2000) Cache.Clear();
            Cache[text] = expr;
        }
        return expr;
    }

    private sealed class Parser(string text)
    {
        private int _pos;

        public ScriptExpr ParseExpression() => ParseOr();

        public void ExpectEnd()
        {
            SkipWhite();
            if (_pos < text.Length) throw new ScriptRuntimeException($"多余的内容「{text[_pos..]}」");
        }

        private ScriptExpr ParseOr()
        {
            var left = ParseAnd();
            while (Match("||")) left = new BinaryExpr("||", left, ParseAnd());
            return left;
        }

        private ScriptExpr ParseAnd()
        {
            var left = ParseCompare();
            while (Match("&&")) left = new BinaryExpr("&&", left, ParseCompare());
            return left;
        }

        private ScriptExpr ParseCompare()
        {
            var left = ParseAdd();
            foreach (var op in new[] { "==", "!=", "<=", ">=", "<", ">" })
            {
                if (Match(op)) return new BinaryExpr(op, left, ParseAdd());
            }
            return left;
        }

        private ScriptExpr ParseAdd()
        {
            var left = ParseMul();
            while (true)
            {
                if (Match("+")) left = new BinaryExpr("+", left, ParseMul());
                else if (Match("-")) left = new BinaryExpr("-", left, ParseMul());
                else return left;
            }
        }

        private ScriptExpr ParseMul()
        {
            var left = ParseUnary();
            while (true)
            {
                if (Match("*")) left = new BinaryExpr("*", left, ParseUnary());
                else if (Match("/")) left = new BinaryExpr("/", left, ParseUnary());
                else if (Match("%")) left = new BinaryExpr("%", left, ParseUnary());
                else return left;
            }
        }

        private ScriptExpr ParseUnary()
        {
            if (Match("!")) return new UnaryExpr("!", ParseUnary());
            if (Match("-")) return new UnaryExpr("-", ParseUnary());
            return ParsePrimary();
        }

        private ScriptExpr ParsePrimary()
        {
            SkipWhite();
            if (_pos >= text.Length) throw new ScriptRuntimeException("表达式不完整");

            var ch = text[_pos];

            if (ch == '(')
            {
                _pos++;
                var inner = ParseExpression();
                SkipWhite();
                if (_pos >= text.Length || text[_pos] != ')') throw new ScriptRuntimeException("缺少右括号");
                _pos++;
                return inner;
            }

            if (ch is '"' or '\'')
            {
                var quote = ch;
                _pos++;
                var builder = new StringBuilder();
                while (_pos < text.Length && text[_pos] != quote)
                {
                    if (text[_pos] == '\\' && _pos + 1 < text.Length)
                    {
                        _pos++;
                        builder.Append(text[_pos] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => text[_pos] });
                    }
                    else
                    {
                        builder.Append(text[_pos]);
                    }
                    _pos++;
                }
                if (_pos >= text.Length) throw new ScriptRuntimeException("字符串没有结束引号");
                _pos++;
                return new LiteralExpr(ScriptValue.Text(builder.ToString()));
            }

            if (char.IsDigit(ch) || (ch == '.' && _pos + 1 < text.Length && char.IsDigit(text[_pos + 1])))
            {
                var start = _pos;
                while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.')) _pos++;
                var number = double.Parse(text[start.._pos], CultureInfo.InvariantCulture);
                return new LiteralExpr(ScriptValue.Number(number));
            }

            if (char.IsLetter(ch) || ch == '_' || ch == '$' || ch > 127)
            {
                if (ch == '$') _pos++;   // 允许 $var 形式
                if (_pos >= text.Length) throw new ScriptRuntimeException("$ 后缺少变量名");
                var start = _pos;
                while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] == '_' || text[_pos] > 127)) _pos++;
                if (_pos == start) throw new ScriptRuntimeException("$ 后缺少变量名");
                var name = text[start.._pos];
                SkipWhite();
                if (_pos < text.Length && text[_pos] == '(')
                {
                    _pos++;
                    var args = new List<ScriptExpr>();
                    SkipWhite();
                    if (_pos < text.Length && text[_pos] == ')')
                    {
                        _pos++;
                    }
                    else
                    {
                        while (true)
                        {
                            args.Add(ParseExpression());
                            SkipWhite();
                            if (_pos < text.Length && text[_pos] == ',') { _pos++; continue; }
                            if (_pos < text.Length && text[_pos] == ')') { _pos++; break; }
                            throw new ScriptRuntimeException("函数参数缺少逗号或右括号");
                        }
                    }
                    return new CallExpr(name, args);
                }

                return name.ToLowerInvariant() switch
                {
                    "true" => new LiteralExpr(ScriptValue.Bool(true)),
                    "false" => new LiteralExpr(ScriptValue.Bool(false)),
                    _ => new VariableExpr(name),
                };
            }

            throw new ScriptRuntimeException($"无法识别的字符「{ch}」");
        }

        private bool Match(string token)
        {
            SkipWhite();
            if (_pos + token.Length > text.Length) return false;
            if (!string.Equals(text.Substring(_pos, token.Length), token, StringComparison.Ordinal)) return false;
            _pos += token.Length;
            return true;
        }

        private void SkipWhite()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
        }
    }
}

/// <summary>宿主接口：运行时只负责控制流，具体动作交给宿主执行。</summary>
public interface IScriptHost
{
    /// <summary>运行时注入表达式求值器，供宿主计算 click/wait 等参数。</summary>
    void AttachEvaluator(Func<string, ScriptValue> evaluator);

    /// <summary>运行时注入变量写入器，宿主可把找图/找色结果写回脚本变量。</summary>
    void AttachVariables(Action<string, ScriptValue> setter);
    ScriptValue GetVariable(string name);
    ScriptValue CallFunction(string name, IReadOnlyList<ScriptValue> args);
    ScriptHostResult ExecuteLeaf(MacroAction action, CancellationToken token);
    void Report(string message);
}

public enum ScriptHostResult
{
    Continue,
    Stop,
    SkipRound,
    Jump,
}

public enum ScriptOutcome
{
    Completed,
    Stopped,
    SkippedRound,
    Jumped,
    Failed,
}

/// <summary>脚本运行时：变量、表达式、if/while/for/loop/break/continue。</summary>
public sealed class ScriptRuntime
{
    private const long MaxSteps = 2_000_000;
    private const int MaxWhileIterations = 200_000;

    private readonly Dictionary<string, ScriptValue> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly IScriptHost _host;
    private readonly CancellationToken _token;
    private readonly IReadOnlyList<MacroAction> _actions;

    private int[] _nextBranch = Array.Empty<int>();
    private int[] _branchSkip = Array.Empty<int>();
    private int[] _loopEnd = Array.Empty<int>();
    private int[] _endKind = Array.Empty<int>();      // 0=普通, 1=while, 2=loop, 3=for, 4=if
    private int[] _loopStart = Array.Empty<int>();

    private sealed class LoopFrame
    {
        public int Start;
        public int End;
        public int Kind;          // 1=while 2=loop 3=for
        public long Remaining;    // loop
        public string VarName = string.Empty;
        public double ForEnd;
        public double ForStep;
        public int Iterations;
    }

    public ScriptRuntime(IReadOnlyList<MacroAction> actions, IScriptHost host, CancellationToken token)
    {
        _actions = actions;
        _host = host;
        _token = token;
        Analyze();
    }

    public MacroAction? JumpTargetMacro { get; private set; }

    private void Analyze()
    {
        var count = _actions.Count;
        _nextBranch = new int[count];
        _branchSkip = new int[count];
        _loopEnd = new int[count];
        _endKind = new int[count];
        _loopStart = new int[count];
        for (var i = 0; i < count; i++)
        {
            _nextBranch[i] = -1;
            _branchSkip[i] = -1;
            _loopEnd[i] = -1;
            _loopStart[i] = -1;
            _endKind[i] = 0;
        }

        // 分析块结构：返回错误时置 _invalid，执行时直接失败
        var stack = new Stack<(int Index, MacroActionKind Kind, List<int> Branches)>();
        var branches = new List<int>();

        for (var i = 0; i < count; i++)
        {
            var action = _actions[i];
            switch (action.Kind)
            {
                case MacroActionKind.If:
                case MacroActionKind.While:
                case MacroActionKind.Loop:
                case MacroActionKind.For:
                    stack.Push((i, action.Kind, new List<int>()));
                    break;

                case MacroActionKind.ElseIf:
                case MacroActionKind.Else:
                    if (stack.Count == 0 || stack.Peek().Kind != MacroActionKind.If)
                    {
                        Invalid($"第 {i + 1} 个动作：{action.Kind} 没有对应的 if");
                        return;
                    }
                    stack.Peek().Branches.Add(i);
                    break;

                case MacroActionKind.EndBlock:
                    if (stack.Count == 0)
                    {
                        Invalid($"第 {i + 1} 个动作：多余的 end");
                        return;
                    }
                    var block = stack.Pop();
                    _loopEnd[block.Index] = i;
                    _loopStart[i] = block.Index;
                    _endKind[i] = block.Kind switch
                    {
                        MacroActionKind.While => 1,
                        MacroActionKind.Loop => 2,
                        MacroActionKind.For => 3,
                        _ => 4,
                    };

                    if (block.Kind == MacroActionKind.If)
                    {
                        var chain = block.Branches;
                        for (var b = 0; b < chain.Count; b++)
                        {
                            _branchSkip[chain[b]] = i + 1;
                            _nextBranch[chain[b]] = b + 1 < chain.Count ? chain[b + 1] : i;
                        }
                        _nextBranch[block.Index] = chain.Count > 0 ? chain[0] : i;
                    }
                    break;
            }
        }

        if (stack.Count > 0)
        {
            Invalid($"有 {stack.Count} 个块没有对应的 end");
        }
    }

    /// <summary>结构是否合法（供保存/运行前校验）。</summary>
    public string? StructureError { get; private set; }

    private void Invalid(string message) => StructureError = message;

    public static string? Validate(IReadOnlyList<MacroAction> actions)
    {
        var runtime = new ScriptRuntime(actions, new NullHost(), CancellationToken.None);
        return runtime.StructureError;
    }
    public ScriptOutcome Execute()
    {
        if (StructureError is not null)
        {
            _host.Report(StructureError);
            return ScriptOutcome.Failed;
        }

        var pc = 0;
        long steps = 0;
        var evalBranch = new HashSet<int>();
        var loops = new List<LoopFrame>();
        var count = _actions.Count;

        _host.AttachEvaluator(Eval);
        _host.AttachVariables((name, value) => _variables[name] = value);

        try
        {
            while (pc >= 0 && pc < count)
            {
                if (_token.IsCancellationRequested) return ScriptOutcome.Stopped;
                if (++steps > MaxSteps)
                {
                    _host.Report("脚本执行步数超过上限，已停止（可能是死循环）");
                    return ScriptOutcome.Failed;
                }

                var action = _actions[pc];
                switch (action.Kind)
                {
                    case MacroActionKind.SetVariable:
                        {
                            var value = Eval(action.Expression);
                            var name = action.VarName;
                            if (string.IsNullOrWhiteSpace(name))
                            {
                                _host.Report("变量名为空");
                                return ScriptOutcome.Failed;
                            }
                            _variables[name] = value;
                            pc++;
                            break;
                        }

                    case MacroActionKind.Log:
                        _host.Report(Eval(action.Expression).AsText());
                        pc++;
                        break;

                    case MacroActionKind.If:
                        {
                            if (Eval(action.Expression).Truthy) { pc++; break; }
                            var target = _nextBranch[pc];
                            if (target < 0) { pc++; break; }
                            evalBranch.Add(target);
                            pc = target;
                            break;
                        }

                    case MacroActionKind.ElseIf:
                        {
                            if (!evalBranch.Remove(pc)) { pc = _branchSkip[pc]; break; }
                            if (Eval(action.Expression).Truthy) { pc++; break; }
                            var target = _nextBranch[pc];
                            if (target < 0) { pc++; break; }
                            evalBranch.Add(target);
                            pc = target;
                            break;
                        }

                    case MacroActionKind.Else:
                        pc = evalBranch.Remove(pc) ? pc + 1 : _branchSkip[pc];
                        break;

                    case MacroActionKind.While:
                        {
                            var frame = loops.Count > 0 && loops[^1].Start == pc ? loops[^1] : null;
                            if (frame is null)
                            {
                                frame = new LoopFrame { Start = pc, End = _loopEnd[pc], Kind = 1 };
                                loops.Add(frame);
                            }

                            if (Eval(action.Expression).Truthy)
                            {
                                if (++frame.Iterations > MaxWhileIterations)
                                {
                                    _host.Report("while 循环次数超过上限，已停止（可能是死循环）");
                                    return ScriptOutcome.Failed;
                                }
                                pc++;
                            }
                            else
                            {
                                loops.RemoveAt(loops.Count - 1);
                                pc = _loopEnd[pc] + 1;
                            }
                            break;
                        }

                    case MacroActionKind.Loop:
                        {
                            var frame = loops.Count > 0 && loops[^1].Start == pc ? loops[^1] : null;
                            if (frame is null)
                            {
                                var total = (long)Math.Round(Eval(action.Expression).AsNumber());
                                if (total < 0 || total > 10_000_000)
                                {
                                    _host.Report("loop 次数无效（0 ~ 10000000）");
                                    return ScriptOutcome.Failed;
                                }
                                frame = new LoopFrame { Start = pc, End = _loopEnd[pc], Kind = 2, Remaining = total };
                                loops.Add(frame);
                            }

                            if (frame.Remaining <= 0)
                            {
                                loops.RemoveAt(loops.Count - 1);
                                pc = _loopEnd[pc] + 1;
                            }
                            else
                            {
                                pc++;
                            }
                            break;
                        }

                    case MacroActionKind.For:
                        {
                            var frame = loops.Count > 0 && loops[^1].Start == pc ? loops[^1] : null;
                            if (frame is null)
                            {
                                var start = Eval(action.ParamA).AsNumber();
                                var end = Eval(action.ParamB).AsNumber();
                                var step = string.IsNullOrWhiteSpace(action.ParamC) ? 1 : Eval(action.ParamC).AsNumber();
                                if (Math.Abs(step) < 1e-12) step = 1;
                                if (!IsValidVariableName(action.VarName))
                                {
                                    _host.Report($"for 的变量名无效：{action.VarName}");
                                    return ScriptOutcome.Failed;
                                }
                                _variables[action.VarName] = ScriptValue.Number(start);
                                frame = new LoopFrame
                                {
                                    Start = pc,
                                    End = _loopEnd[pc],
                                    Kind = 3,
                                    VarName = action.VarName,
                                    ForEnd = end,
                                    ForStep = step,
                                };
                                loops.Add(frame);
                            }

                            var current = _variables.TryGetValue(frame.VarName, out var value) ? value.AsNumber() : 0;
                            var keepsGoing = frame.ForStep > 0 ? current <= frame.ForEnd + 1e-9 : current >= frame.ForEnd - 1e-9;
                            if (!keepsGoing)
                            {
                                loops.RemoveAt(loops.Count - 1);
                                pc = _loopEnd[pc] + 1;
                            }
                            else
                            {
                                _variables[frame.VarName] = ScriptValue.Number(current);
                                pc++;
                            }
                            break;
                        }

                    case MacroActionKind.Break:
                        {
                            if (loops.Count == 0) { pc++; break; }
                            var frame = loops[^1];
                            loops.RemoveAt(loops.Count - 1);
                            pc = frame.End + 1;
                            break;
                        }

                    case MacroActionKind.Continue:
                        {
                            if (loops.Count == 0) { pc++; break; }
                            var frame = loops[^1];
                            if (frame.Kind == 1) pc = frame.Start;
                            else pc = frame.End;   // loop/for 在 end 处自增
                            break;
                        }

                    case MacroActionKind.EndBlock:
                        {
                            var kind = _endKind[pc];
                            if (kind == 1)
                            {
                                if (loops.Count > 0) pc = loops[^1].Start;
                                else pc++;
                                break;
                            }
                            if (kind == 2)
                            {
                                if (loops.Count == 0) { pc++; break; }
                                var frame = loops[^1];
                                frame.Remaining--;
                                if (frame.Remaining > 0) pc = frame.Start + 1;
                                else
                                {
                                    loops.RemoveAt(loops.Count - 1);
                                    pc++;
                                }
                                break;
                            }
                            if (kind == 3)
                            {
                                if (loops.Count == 0) { pc++; break; }
                                var frame = loops[^1];
                                var current = _variables.TryGetValue(frame.VarName, out var value) ? value.AsNumber() : 0;
                                current += frame.ForStep;
                                _variables[frame.VarName] = ScriptValue.Number(current);
                                var keepsGoing = frame.ForStep > 0 ? current <= frame.ForEnd + 1e-9 : current >= frame.ForEnd - 1e-9;
                                if (keepsGoing) pc = frame.Start + 1;
                                else
                                {
                                    loops.RemoveAt(loops.Count - 1);
                                    pc++;
                                }
                                break;
                            }

                            pc++;
                            break;
                        }

                    default:
                        {
                            var result = _host.ExecuteLeaf(action, _token);
                            switch (result)
                            {
                                case ScriptHostResult.Stop: return ScriptOutcome.Stopped;
                                case ScriptHostResult.SkipRound: return ScriptOutcome.SkippedRound;
                                case ScriptHostResult.Jump: return ScriptOutcome.Jumped;
                                default: pc++; break;
                            }
                            break;
                        }
                }
            }

            return ScriptOutcome.Completed;
        }
        catch (ScriptRuntimeException ex)
        {
            _host.Report("脚本错误：" + ex.Message);
            return ScriptOutcome.Failed;
        }
    }

    private ScriptValue Eval(string text)
        => ScriptExpression.ParseCached(text).Eval(GetVariable, CallFunction);

    internal ScriptValue GetVariable(string name)
    {
        // 用户变量优先，其余交给宿主（内置变量由宿主提供）
        if (_variables.TryGetValue(name, out var value)) return value;
        return _host.GetVariable(name);
    }

    private ScriptValue CallFunction(string name, IReadOnlyList<ScriptValue> args)
        => _host.CallFunction(name, args);

    private static bool IsValidVariableName(string name)
        => !string.IsNullOrWhiteSpace(name) && name.All(c => char.IsLetterOrDigit(c) || c == '_' || c > 127);

    /// <summary>内置函数实现（宿主可覆盖同名函数）。</summary>
    public static ScriptValue BuiltinFunction(string name, IReadOnlyList<ScriptValue> args)
    {
        static ScriptValue Arg(IReadOnlyList<ScriptValue> a, int i) => i < a.Count ? a[i] : ScriptValue.Number(0);

        var lower = name.ToLowerInvariant();
        switch (lower)
        {
            case "random":
                {
                    var min = (int)Math.Round(Arg(args, 0).AsNumber());
                    var max = (int)Math.Round(Arg(args, 1).AsNumber());
                    if (max < min) (min, max) = (max, min);
                    return ScriptValue.Number(Random.Shared.Next(min, (int)Math.Min(int.MaxValue, (long)max + 1)));
                }
            case "randomf":
                {
                    var min = Arg(args, 0).AsNumber();
                    var max = Arg(args, 1).AsNumber();
                    if (max < min) (min, max) = (max, min);
                    return ScriptValue.Number(min + Random.Shared.NextDouble() * (max - min));
                }
            case "abs": return ScriptValue.Number(Math.Abs(Arg(args, 0).AsNumber()));
            case "min": return ScriptValue.Number(Math.Min(Arg(args, 0).AsNumber(), Arg(args, 1).AsNumber()));
            case "max": return ScriptValue.Number(Math.Max(Arg(args, 0).AsNumber(), Arg(args, 1).AsNumber()));
            case "round": return ScriptValue.Number(Math.Round(Arg(args, 0).AsNumber()));
            case "floor": return ScriptValue.Number(Math.Floor(Arg(args, 0).AsNumber()));
            case "ceil": return ScriptValue.Number(Math.Ceiling(Arg(args, 0).AsNumber()));
            case "sqrt": return ScriptValue.Number(Math.Sqrt(Math.Max(0, Arg(args, 0).AsNumber())));
            case "pow": return ScriptValue.Number(Math.Pow(Arg(args, 0).AsNumber(), Arg(args, 1).AsNumber()));
            case "len": return ScriptValue.Number(Arg(args, 0).AsText().Length);
            case "upper": return ScriptValue.Text(Arg(args, 0).AsText().ToUpperInvariant());
            case "lower": return ScriptValue.Text(Arg(args, 0).AsText().ToLowerInvariant());
            case "contains": return ScriptValue.Bool(Arg(args, 0).AsText().Contains(Arg(args, 1).AsText(), StringComparison.Ordinal));
            case "str": return ScriptValue.Text(Arg(args, 0).AsText());
            case "num": return ScriptValue.Number(Arg(args, 0).AsNumber());
            default:
                throw new ScriptRuntimeException($"未知函数「{name}」");
        }
    }

    private sealed class NullHost : IScriptHost
    {
        public void AttachEvaluator(Func<string, ScriptValue> evaluator) { }
        public void AttachVariables(Action<string, ScriptValue> setter) { }
        public ScriptValue GetVariable(string name) => ScriptValue.Number(0);
        public ScriptValue CallFunction(string name, IReadOnlyList<ScriptValue> args) => BuiltinFunction(name, args);
        public ScriptHostResult ExecuteLeaf(MacroAction action, CancellationToken token) => ScriptHostResult.Continue;
        public void Report(string message) { }
    }
}

