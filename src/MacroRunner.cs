using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WinuiClicker;

/// <summary>宏执行结果。</summary>
public enum MacroRunResult
{
    Completed,
    Stopped,
    Failed,
}

/// <summary>逐动作执行宏（兼容常见连点器的宏格式）。</summary>
public sealed class MacroRunner : IScriptHost
{
    private const int MaxCallDepth = 8;

    public event Action<string>? Status;
    public event Action<long>? CounterChanged;

    private long _counter;
    private IReadOnlyList<MacroInfo> _all = Array.Empty<MacroInfo>();
    private int _depth;
    private MacroInfo? _jumpTarget;
    private Func<string, ScriptValue>? _evaluate;

    /// <summary>运行一个宏直到结束或被取消。</summary>
    public MacroRunResult Run(MacroInfo macro, IReadOnlyList<MacroInfo> all, CancellationToken token)
    {
        return RunCore(macro, all, token, 0, out _);
    }

    private MacroRunResult RunCore(MacroInfo macro, IReadOnlyList<MacroInfo> all, CancellationToken token, int depth, out bool jumped)
    {
        jumped = false;
        if (depth > MaxCallDepth)
        {
            Status?.Invoke("宏调用层级过深，已停止");
            return MacroRunResult.Failed;
        }

        var actions = macro.Actions.OrderBy(a => a.Order).ToList();
        var rounds = 0;

        while (!token.IsCancellationRequested)
        {
            _all = all;
            _depth = depth;
            _jumpTarget = null;

            var runtime = new ScriptRuntime(actions, this, token);
            var outcome = runtime.Execute();
            switch (outcome)
            {
                case ScriptOutcome.Stopped:
                    return MacroRunResult.Stopped;
                case ScriptOutcome.Failed:
                    return MacroRunResult.Failed;
                case ScriptOutcome.Jumped:
                    if (_jumpTarget is null) return MacroRunResult.Failed;
                    jumped = true;
                    return RunCore(_jumpTarget, all, token, depth + 1, out _);
            }

            rounds++;
            if (!macro.LoopEnabled) break;
            if (macro.LoopCount > 0 && rounds >= macro.LoopCount) break;

            Sleep(macro.IntervalMs, token);
        }

        return token.IsCancellationRequested ? MacroRunResult.Stopped : MacroRunResult.Completed;
    }

    // ================= IScriptHost =================

    void IScriptHost.AttachEvaluator(Func<string, ScriptValue> evaluator) => _evaluate = evaluator;

    private Action<string, ScriptValue>? _setVariable;
    void IScriptHost.AttachVariables(Action<string, ScriptValue> setter) => _setVariable = setter;

    ScriptValue IScriptHost.GetVariable(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "count": return ScriptValue.Number(_counter);
            case "mouse_x": return ScriptValue.Number(Native.GetCursorPosition().X);
            case "mouse_y": return ScriptValue.Number(Native.GetCursorPosition().Y);
            case "screen_w": return ScriptValue.Number(Native.PrimaryScreenBounds().Width);
            case "screen_h": return ScriptValue.Number(Native.PrimaryScreenBounds().Height);
            case "now": return ScriptValue.Number(DateTimeOffset.Now.ToUnixTimeSeconds());
            case "tick": return ScriptValue.Number(Environment.TickCount64);
            default: throw new ScriptRuntimeException($"未定义的变量「{name}」");
        }
    }

    ScriptValue IScriptHost.CallFunction(string name, IReadOnlyList<ScriptValue> args)
        => ScriptRuntime.BuiltinFunction(name, args);

    void IScriptHost.Report(string message)
    {
        Status?.Invoke(message);
        Log.Write("[脚本] " + message);
    }

    ScriptHostResult IScriptHost.ExecuteLeaf(MacroAction action, CancellationToken token)
        => Execute(action, _all, token, _depth);

    private double NumberArg(string expression, double fallback)
        => string.IsNullOrWhiteSpace(expression) ? fallback : (_evaluate?.Invoke(expression).AsNumber() ?? fallback);

    private ScriptHostResult Execute(MacroAction action, IReadOnlyList<MacroInfo> all, CancellationToken token, int depth)
    {
        Log.Write($"  动作[{depth}] {action.Kind} {action.Describe()}");
        switch (action.Kind)
        {
            case MacroActionKind.MouseClick:
                if (string.Equals(action.Operation, "MoveTo", StringComparison.OrdinalIgnoreCase))
                {
                    Native.MoveTo((int)Math.Round(NumberArg(action.ParamA, action.X)),
                                  (int)Math.Round(NumberArg(action.ParamB, action.Y)));
                    return ScriptHostResult.Continue;
                }

                if (string.Equals(action.PositionMode, "Current", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(action.ParamA))
                {
                    Native.Click(action.ToMouseButton());
                }
                else
                {
                    Native.ClickAt(
                        (int)Math.Round(NumberArg(action.ParamA, action.X)),
                        (int)Math.Round(NumberArg(action.ParamB, action.Y)),
                        action.ToMouseButton());
                }

                Count();
                return ScriptHostResult.Continue;

            case MacroActionKind.Wait:
                Sleep((int)Math.Round(NumberArg(action.ParamA, action.WaitSeconds) * 1000), token);
                return ScriptHostResult.Continue;

            case MacroActionKind.KeyPress:
                Native.PressKey(action.VirtualKey, action.Modifiers);
                Count();
                return ScriptHostResult.Continue;

            case MacroActionKind.MouseScroll:
                Native.Scroll(action.Direction, (int)Math.Clamp(Math.Round(NumberArg(action.ParamC, action.Notches)), 1, 100),
                              action.X, action.Y);
                Count();
                return ScriptHostResult.Continue;

            case MacroActionKind.FindColor:
                return Map(RunFindColor(action, token));

            case MacroActionKind.FindImage:
                return Map(RunFindImage(action));

            case MacroActionKind.ExecuteMacro:
                {
                    var target = all.FirstOrDefault(m => m.Id == action.TargetMacroId)
                                 ?? all.FirstOrDefault(m => string.Equals(m.Name, action.TargetMacroName, StringComparison.CurrentCultureIgnoreCase));
                    if (target is null)
                    {
                        Status?.Invoke($"找不到目标宏：{action.TargetMacroName}");
                        return ScriptHostResult.Stop;
                    }

                    if (string.Equals(action.TransferMode, "Jump", StringComparison.OrdinalIgnoreCase))
                    {
                        _jumpTarget = target;
                        return ScriptHostResult.Jump;
                    }

                    RunCore(target, all, token, depth + 1, out _);
                    return ScriptHostResult.Continue;
                }

            default:
                return ScriptHostResult.Continue;
        }
    }

    private static ScriptHostResult Map(ActionResult result) => result switch
    {
        ActionResult.Stop => ScriptHostResult.Stop,
        ActionResult.SkipRound => ScriptHostResult.SkipRound,
        ActionResult.Jump => ScriptHostResult.Jump,
        _ => ScriptHostResult.Continue,
    };

    private enum ActionResult
    {
        Continue,
        SkipRound,
        Stop,
        Jump,
    }

    private ActionResult RunFindColor(MacroAction action, CancellationToken token)
    {
        var color = ParseColor(action.TargetColor);
        if (color is null)
        {
            Status?.Invoke($"颜色格式错误：{action.TargetColor}");
            return ActionResult.Stop;
        }

        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(100, action.TimeoutMs));
        do
        {
            if (token.IsCancellationRequested) return ActionResult.Stop;
            var scope = ResolveScope(action.Scope);
            using var bitmap = ScreenCapture.Capture(scope);
            var found = ScreenCapture.FindColor(bitmap, scope, color.Value, action.Tolerance);
            if (found is not null)
            {
                Log.Write($"  找色命中 ({found.Value.X},{found.Value.Y}) 搜索区域 {scope}");
                Count();
                switch (action.Operation)
                {
                    case "MoveTo":
                        Native.SetCursorPos(found.Value.X, found.Value.Y);
                        break;
                    case "RightClick":
                        Native.ClickAt(found.Value.X, found.Value.Y, MouseButton.Right);
                        break;
                    default:
                        Native.ClickAt(found.Value.X, found.Value.Y, MouseButton.Left);
                        break;
                }
                return ActionResult.Continue;
            }

            Sleep(50, token);
        }
        while (DateTime.UtcNow < deadline);

        _setVariable?.Invoke("found", ScriptValue.Bool(false));
        Status?.Invoke("找色失败：" + action.TargetColor);
        return action.NotFound switch
        {
            NotFoundBehavior.SkipStep => ActionResult.Continue,
            NotFoundBehavior.EndRound => ActionResult.SkipRound,
            _ => ActionResult.Stop,
        };
    }

    private ActionResult RunFindImage(MacroAction action)
    {
        var templatePath = ResolveImagePath(action.ImagePath);
        if (templatePath is null)
        {
            Status?.Invoke($"找不到图片：{action.ImagePath}");
            return action.NotFound == NotFoundBehavior.Stop ? ActionResult.Stop : ActionResult.Continue;
        }

        using var template = new Bitmap(templatePath);
        var scope = ResolveScope(action.Scope);
        using var screen = ScreenCapture.Capture(scope);
        var match = ScreenCapture.FindImage(screen, scope, template, action.MatchThreshold, out var score);
        Log.Write($"  找图 模板 {template.Width}x{template.Height} 搜索区域 {scope} 结果 {(match is null ? "未命中" : $"({match.Value.X},{match.Value.Y})")} 最佳匹配度 {score:P1}");
        if (match is null)
        {
            _setVariable?.Invoke("found", ScriptValue.Bool(false));
            Status?.Invoke($"找图未匹配：{Path.GetFileName(action.ImagePath)}");
            return action.NotFound switch
            {
                NotFoundBehavior.SkipStep => ActionResult.Continue,
                NotFoundBehavior.EndRound => ActionResult.SkipRound,
                _ => ActionResult.Stop,
            };
        }

        Count();
        var targetX = match.Value.X + action.OffsetX;
        var targetY = match.Value.Y + action.OffsetY;
        switch (action.Operation)
        {
            case "MoveTo":
                Native.SetCursorPos(targetX, targetY);
                break;
            case "RightClick":
                Native.ClickAt(targetX, targetY, MouseButton.Right);
                break;
            default:
                Native.ClickAt(targetX, targetY, MouseButton.Left);
                break;
        }
        return ActionResult.Continue;
    }

    private static Rectangle ResolveScope(SearchScope scope)
    {
        if (!scope.IsEmpty)
        {
            return new Rectangle(scope.X, scope.Y, scope.Width, scope.Height);
        }

        var bounds = Native.PrimaryScreenBounds();
        return bounds;
    }

    private static string? ResolveImagePath(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        if (Path.IsPathRooted(imagePath) && File.Exists(imagePath)) return imagePath;

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, imagePath),
            Path.Combine(AppContext.BaseDirectory, "Data", imagePath),
            Path.Combine(AppContext.BaseDirectory, "Data", "screenshots", imagePath),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static Color? ParseColor(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.TrimStart('#');
        if (value.Length != 6) return null;
        try
        {
            var r = Convert.ToInt32(value.Substring(0, 2), 16);
            var g = Convert.ToInt32(value.Substring(2, 2), 16);
            var b = Convert.ToInt32(value.Substring(4, 2), 16);
            return Color.FromArgb(r, g, b);
        }
        catch
        {
            return null;
        }
    }

    private void Count()
    {
        _counter++;
        CounterChanged?.Invoke(_counter);
    }

    private static void Sleep(int milliseconds, CancellationToken token)
    {
        if (milliseconds <= 0) return;

        // 分段睡眠：避免使用 token.WaitHandle（源被释放后会抛 ObjectDisposedException）
        var remaining = milliseconds;
        while (remaining > 0 && !token.IsCancellationRequested)
        {
            var slice = Math.Min(50, remaining);
            Thread.Sleep(slice);
            remaining -= slice;
        }
    }
}

/// <summary>屏幕抓取与匹配。</summary>
internal static class ScreenCapture
{
    public static Bitmap Capture(Rectangle bounds)
    {
        var bitmap = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    public static Point? FindColor(Bitmap bitmap, Rectangle bounds, Color target, int tolerance)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                var pointer = (byte*)data.Scan0;
                for (var y = 0; y < bitmap.Height; y++)
                {
                    var row = pointer + y * data.Stride;
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        var pixel = row + x * 4;
                        if (Math.Abs(pixel[2] - target.R) <= tolerance &&
                            Math.Abs(pixel[1] - target.G) <= tolerance &&
                            Math.Abs(pixel[0] - target.B) <= tolerance)
                        {
                            return new Point(bounds.X + x, bounds.Y + y);
                        }
                    }
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return null;
    }

    /// <summary>多尺度匹配：1:1 命中就停，未命中再试 95% / 105% 缩放。</summary>
    private static readonly double[] MatchScales = { 1.0, 0.95, 1.05 };

    public static Point? FindImage(Bitmap screen, Rectangle bounds, Bitmap template, double threshold, out double bestScore)
    {
        bestScore = 0;
        if (template.Width > screen.Width || template.Height > screen.Height) return null;

        Point? bestPoint = null;
        double best = 0;

        foreach (var scale in MatchScales)
        {
            Bitmap? scaled = null;
            try
            {
                var tpl = template;
                if (Math.Abs(scale - 1.0) > 0.001)
                {
                    scaled = ResizeTemplate(template, scale);
                    tpl = scaled;
                }

                if (tpl.Width > screen.Width || tpl.Height > screen.Height) continue;

                var (pt, score) = MatchBest(screen, tpl);
                if (pt is not null && score > best)
                {
                    best = score;
                    bestPoint = new Point(
                        bounds.X + pt.Value.X + tpl.Width / 2,
                        bounds.Y + pt.Value.Y + tpl.Height / 2);
                }

                // 1:1 已达标就不浪费时间试缩放档
                if (best >= threshold && Math.Abs(scale - 1.0) < 0.001) break;
            }
            finally
            {
                scaled?.Dispose();
            }
        }

        bestScore = best;
        return bestPoint is not null && best >= threshold ? bestPoint : null;
    }

    /// <summary>返回最佳候选（模板左上角坐标）与得分，不判断阈值。</summary>
    private static (Point? Point, double Score) MatchBest(Bitmap screen, Bitmap template)
    {
        // ---- 1) 8 倍金字塔粗筛：在大图上只做小图匹配 ----
        if (template.Width >= 24 && template.Height >= 12)
        {
            try
            {
                using var smallScreen = Downscale(screen, 8);
                using var smallTemplate = Downscale(template, 8);

                if (smallTemplate.Width >= 2 && smallTemplate.Height >= 2 &&
                    smallTemplate.Width <= smallScreen.Width && smallTemplate.Height <= smallScreen.Height)
                {
                    var coarseRegion = new Rectangle(
                        0, 0,
                        smallScreen.Width - smallTemplate.Width + 1,
                        smallScreen.Height - smallTemplate.Height + 1);

                    var coarse = MatchBitmap(smallScreen, smallTemplate, coarseRegion, 1, 1, out _, out _);
                    if (coarse is not null)
                    {
                        // 回到原图，在候选点附近 ±16px 精修
                        var rx = Math.Max(0, coarse.Value.X * 8 - 16);
                        var ry = Math.Max(0, coarse.Value.Y * 8 - 16);
                        var rw = Math.Min(screen.Width - template.Width - rx + 1, template.Width + 32);
                        var rh = Math.Min(screen.Height - template.Height - ry + 1, template.Height + 32);

                        if (rw > 0 && rh > 0)
                        {
                            var fine = MatchBitmap(
                                screen, template,
                                new Rectangle(rx, ry, rw, rh),
                                1, 2,
                                out var fineDiff, out var fineSamples);

                            if (fine is not null && fineSamples > 0)
                            {
                                var score = Math.Max(0, 1.0 - (double)fineDiff / (fineSamples * 255));
                                if (score >= 0.6) return (fine, score);
                            }
                        }
                    }
                }
            }
            catch
            {
                // 金字塔失败就退回全图扫描
            }
        }

        // ---- 2) 全图两级扫描（小模板或金字塔未命中时的兜底）----
        var full = MatchBitmap(
            screen, template,
            new Rectangle(0, 0, screen.Width - template.Width + 1, screen.Height - template.Height + 1),
            2, 2,
            out var bestDiff, out var samples);

        if (full is not null && samples > 0)
        {
            return (full, Math.Max(0, 1.0 - (double)bestDiff / (samples * 255)));
        }

        return (null, 0);
    }

    /// <summary>按比例缩放模板（多尺度匹配用）。</summary>
    private static Bitmap ResizeTemplate(Bitmap source, double scale)
    {
        var width = Math.Max(2, (int)Math.Round(source.Width * scale));
        var height = Math.Max(2, (int)Math.Round(source.Height * scale));
        var result = new Bitmap(width, height, PixelFormat.Format32bppArgb);

        using var graphics = Graphics.FromImage(result);
        graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        graphics.DrawImage(source, 0, 0, width, height);
        return result;
    }

    /// <summary>按 1/N 缩小位图（用于金字塔粗筛）。</summary>
    private static Bitmap Downscale(Bitmap source, int factor)
    {
        var width = Math.Max(1, source.Width / factor);
        var height = Math.Max(1, source.Height / factor);
        var result = new Bitmap(width, height, PixelFormat.Format32bppArgb);

        using var graphics = Graphics.FromImage(result);
        graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        graphics.DrawImage(source, 0, 0, width, height);
        return result;
    }

    /// <summary>在指定区域内寻找最佳匹配位置（返回左上角坐标）。</summary>
    private static Point? MatchBitmap(
        Bitmap screen, Bitmap template, Rectangle region,
        int searchStep, int sampleStep,
        out long bestDiff, out long samples)
    {
        bestDiff = long.MaxValue;
        samples = 0;
        if (region.Width <= 0 || region.Height <= 0) return null;

        var screenData = screen.LockBits(
            new Rectangle(0, 0, screen.Width, screen.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var templateData = template.LockBits(
            new Rectangle(0, 0, template.Width, template.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

        try
        {
            unsafe
            {
                var screenPtr = (byte*)screenData.Scan0;
                var templatePtr = (byte*)templateData.Scan0;

                var step = Math.Max(1, sampleStep);
                samples = ((template.Width + step - 1) / step) * ((template.Height + step - 1) / step) * 3;

                // 只做「明显不像」的剪枝（允许 ~45% 差异），阈值判断交给调用方，
                // 避免把低于阈值但接近的候选提前丢掉
                var pruneLimit = (long)(samples * 255 * 0.45);

                long best = long.MaxValue;
                Point? bestPoint = null;

                unsafe long Diff(byte* screenOrigin, int sample)
                {
                    long diff = 0;
                    for (var ty = 0; ty < template.Height; ty += sample)
                    {
                        var screenLine = screenOrigin + ty * screenData.Stride;
                        var templateLine = templatePtr + ty * templateData.Stride;
                        for (var tx = 0; tx < template.Width; tx += sample)
                        {
                            var s = screenLine + tx * 4;
                            var t = templateLine + tx * 4;
                            diff += Math.Abs(s[0] - t[0]) + Math.Abs(s[1] - t[1]) + Math.Abs(s[2] - t[2]);
                            if (diff > pruneLimit) return -1;
                        }
                    }
                    return diff;
                }

                for (var y = 0; y < region.Height; y += searchStep)
                {
                    var screenRow = screenPtr + (region.Y + y) * screenData.Stride;
                    for (var x = 0; x < region.Width; x += searchStep)
                    {
                        var origin = screenRow + (region.X + x) * 4;

                        // 稀疏剪枝（步长 = 2×采样步长）
                        if (step > 1 && Diff(origin, step * 2) < 0) continue;

                        var diff = Diff(origin, step);
                        if (diff < 0) continue;

                        if (diff < best)
                        {
                            best = diff;
                            bestPoint = new Point(region.X + x, region.Y + y);
                        }
                    }
                }

                bestDiff = best;
                return bestPoint;
            }
        }
        finally
        {
            screen.UnlockBits(screenData);
            template.UnlockBits(templateData);
        }
    }
}



