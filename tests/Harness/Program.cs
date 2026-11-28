using System.Text;
using WinuiClicker;

namespace WinuiClicker
{
    /// <summary>与主工程一致的鼠标键枚举（测试工程只编译解析相关文件）。</summary>
    public enum MouseButton
    {
        Left,
        Right,
        Middle,
    }

    /// <summary>MacroStore / Settings 需要的日志桩。</summary>
    public static class Log
    {
        public static void Write(string message)
        {
        }
    }
}

namespace ScriptTest
{
    public static class Program
    {
        private static int _failed;

        public static int Main()
        {
            Console.OutputEncoding = Encoding.UTF8;

            // 1) 正常脚本：wait + click + key + loop(2) x scroll => 5 个动作
            var ok = ScriptParser.Parse("""
                # 注释
                wait 0.5
                click 100 200 left
                key ctrl+shift+s
                loop 2
                  scroll up 1
                end
                """);
            Check("正常脚本无错误", ok.Ok, string.Join("; ", ok.Errors));
            Check("动作数量=6", ok.Actions.Count == 6, ok.Actions.Count.ToString());
            Check("顺序 0..5", ok.Actions.Select(a => a.Order).SequenceEqual(new[] { 0, 1, 2, 3, 4, 5 }), "order");
            Check("第1个是 Wait 0.5", ok.Actions[0].Kind == MacroActionKind.Wait && Math.Abs(ok.Actions[0].WaitSeconds - 0.5) < 1e-9, ok.Actions[0].Kind.ToString());
            Check("第2个是点击(100,200)", ok.Actions[1].Kind == MacroActionKind.MouseClick && ok.Actions[1].X == 100 && ok.Actions[1].Y == 200 && ok.Actions[1].Operation == "Click", "click");
            Check("第3个是 Ctrl+Shift+S", ok.Actions[2].Kind == MacroActionKind.KeyPress && ok.Actions[2].VirtualKey == 0x53 && ok.Actions[2].Modifiers == 6, $"vk=0x{ok.Actions[2].VirtualKey:X2} mod={ok.Actions[2].Modifiers}");
            Check("loop 生成循环标记", ok.Actions.Count(a => a.Kind == MacroActionKind.Loop) == 1 && ok.Actions.Count(a => a.Kind == MacroActionKind.MouseScroll) == 1, "loop marker");

            // 2) 裸 click => 当前位置
            var bare = ScriptParser.Parse("click");
            Check("裸 click 使用当前位置", bare.Ok && bare.Actions.Count == 1 && bare.Actions[0].PositionMode == "Current", bare.Actions.Count.ToString());

            // 3) move => MoveTo
            var move = ScriptParser.Parse("move 10 20");
            Check("move 生成 MoveTo", move.Ok && move.Actions[0].Operation == "MoveTo" && move.Actions[0].X == 10, "move");

            // 4) 错误命令带行号
            var bad = ScriptParser.Parse("wait 0.5\nnope 1");
            Check("未知命令报错", !bad.Ok && bad.Errors.Any(e => e.Contains("第 2 行")), string.Join("; ", bad.Errors));

            // 5) 缺少 end
            var unclosed = ScriptParser.Parse("loop 3\nwait 1");
            Check("缺少 end 报错", !unclosed.Ok && unclosed.Errors.Any(e => e.Contains("缺少")), string.Join("; ", unclosed.Errors));

            // 6) 嵌套循环 2 x 3 = 6
            var nested = ScriptParser.Parse("loop 2\n loop 3\n  wait 0.1\n end\nend");
            Check("嵌套循环结构正确", nested.Ok && nested.Actions.Count == 5 && nested.Actions.Count(a => a.Kind == MacroActionKind.Loop) == 2, $"{nested.Actions.Count} err={string.Join("; ", nested.Errors)}");

            // 7) 导出再解析（往返）
            var export = ScriptParser.Export(ok.Actions);
            var round = ScriptParser.Parse(export);
            Check("导出可被重新解析", round.Ok && round.Actions.Count == ok.Actions.Count, $"count={round.Actions.Count} err={string.Join("; ", round.Errors)}");

            // 8) 循环次数非法
            var zero = ScriptParser.Parse("loop -1\nwait 1\nend");
            Check("循环次数为负报错", !zero.Ok, "loop-1");

            // 9) 中文命令
            var cn = ScriptParser.Parse("等待 1\n点击 5 6 右\n滚轮 上 2\n循环 2\n 按键 空格\n结束");
            Check("中文命令可用", cn.Ok && cn.Actions.Count == 6, $"count={cn.Actions.Count} err={string.Join("; ", cn.Errors)}");
            Check("中文右键=RightClick", cn.Ok && cn.Actions[1].Operation == "RightClick", "right");

            // 10) 组合键非法
            var badKey = ScriptParser.Parse("key ctrl+nosuch");
            Check("非法按键报错", !badKey.Ok, "badkey");

            ScriptLanguageTests();
            SafetyTests();

            Console.WriteLine(_failed == 0 ? "ALL_TESTS_PASSED" : $"FAILED={_failed}");
            return _failed == 0 ? 0 : 1;
        }

        private static void ScriptLanguageTests()
        {
            // ---- 表达式 ----
            Check("表达式优先级", EvalText("1 + 2 * 3") == 7, "1+2*3");
            Check("表达式括号", EvalText("(1 + 2) * 3") == 9, "(1+2)*3");
            Check("表达式比较与逻辑", EvalText("1 < 2 && 3 > 2") != 0, "cmp/logic");
            Check("表达式字符串拼接", EvalText("len(\"abc\" + \"de\")") == 5, "concat");
            Check("表达式内置函数", Math.Abs(EvalText("max(3, min(5, 4)) + abs(-2)") - 6) < 1e-9, "funcs");
            Check("表达式非法", !ScriptExpression.TryParse("1 +", out _, out _), "bad expr");

            // ---- 结构校验 ----
            var noEnd = ScriptParser.Parse("if 1\nwait 1");
            Check("if 缺少 end 报错", !noEnd.Ok, "no end");
            var badBreak = ScriptParser.Parse("break");
            Check("break 在循环外报错", !badBreak.Ok, "break outside");
            var badElse = ScriptParser.Parse("else\nwait 1");
            Check("else 无 if 报错", !badElse.Ok, "else outside");

            // ---- if / elif / else ----
            var branch = ScriptParser.Parse("""
                set x = 2
                if x == 1
                  log "a"
                elif x == 2
                  log "b"
                else
                  log "c"
                end
                """);
            var branchOutcome = RunScript(branch, out var branchHost);
            Check("if/elif 分支正确", branchOutcome == ScriptOutcome.Completed && branchHost.Reports.Contains("b"), $"outcome={branchOutcome} reports={string.Join("|", branchHost.Reports)}");

            // ---- for 求和 ----
            var sum = ScriptParser.Parse("""
                set total = 0
                for i = 1 to 5
                  set total = total + i
                end
                log total
                """);
            var sumOutcome = RunScript(sum, out var sumHost);
            Check("for 求和 = 15", sumOutcome == ScriptOutcome.Completed && sumHost.Reports.Contains("15"), $"outcome={sumOutcome} reports={string.Join("|", sumHost.Reports)}");

            // ---- while + break / continue ----
            var loop = ScriptParser.Parse("""
                set n = 0
                set total = 0
                while n < 10
                  set n = n + 1
                  if n == 3
                    continue
                  end
                  if n == 6
                    break
                  end
                  set total = total + n
                end
                log total
                """);
            var loopOutcome = RunScript(loop, out var loopHost);
            Check("while/break/continue 逻辑", loopOutcome == ScriptOutcome.Completed && loopHost.Reports.Contains("12"),
                $"outcome={loopOutcome} reports={string.Join("|", loopHost.Reports)}");

            // ---- 变量参与命令参数 ----
            var click = ScriptParser.Parse("""
                set x = 100
                click (x + 10) (x * 2) left
                """);
            var clickOutcome = RunScript(click, out var clickHost);
            Check("命令参数支持表达式", clickOutcome == ScriptOutcome.Completed && clickHost.LastParam == "110,200",
                $"outcome={clickOutcome} param={clickHost.LastParam}");

            // ---- 未定义变量 ----
            var undefined = ScriptParser.Parse("click y 1");
            var undefinedOutcome = RunScript(undefined, out var undefinedHost);
            Check("未定义变量报错", undefinedOutcome == ScriptOutcome.Failed && undefinedHost.Reports.Any(r => r.Contains("未定义")),
                $"outcome={undefinedOutcome} reports={string.Join("|", undefinedHost.Reports)}");

            // ---- loop 0 不执行 ----
            var zero = ScriptParser.Parse("loop 0\n wait 1\nend\nlog \"done\"");
            var zeroOutcome = RunScript(zero, out var zeroHost);
            Check("loop 0 跳过循环体", zeroOutcome == ScriptOutcome.Completed && zeroHost.Leaves.Count == 0 && zeroHost.Reports.Contains("done"),
                $"leaves={zeroHost.Leaves.Count} reports={string.Join("|", zeroHost.Reports)}");

            // ---- SkipRound 传播 ----
            var skip = ScriptParser.Parse("click 1 2 left");
            var skipOutcome = RunScript(skip, out _, a => a.Kind == MacroActionKind.MouseClick ? ScriptHostResult.SkipRound : ScriptHostResult.Continue);
            Check("SkipRound 向上传播", skipOutcome == ScriptOutcome.SkippedRound, skipOutcome.ToString());

            // ---- 导出往返 ----
            var exportText = ScriptParser.Export(sum.Actions);
            var reparsed = ScriptParser.Parse(exportText);
            Check("控制流导出往返", reparsed.Ok && reparsed.Actions.Count == sum.Actions.Count,
                $"count={reparsed.Actions.Count} err={string.Join("; ", reparsed.Errors)}");

            // if/elif/else 结构导出后再解析
            var branchText = ScriptParser.Export(branch.Actions);
            var branchBack = ScriptParser.Parse(branchText);
            Check("if/elif 导出往返", branchBack.Ok && branchBack.Actions.Count == branch.Actions.Count,
                $"count={branchBack.Actions.Count} err={string.Join("; ", branchBack.Errors)}");

            // while + if + break 组合结构可保存（结构校验通过）
            var mixed = ScriptParser.Parse("""
                set i = 0
                while i < 5
                  set i = i + 1
                  if i == 3
                    break
                  end
                end
                """);
            Check("混合结构校验通过", mixed.Ok && ScriptRuntime.Validate(mixed.Actions) is null,
                $"err={string.Join("; ", mixed.Errors)}");
        }

        private static double EvalText(string text)
        {
            var expr = ScriptExpression.ParseCached(text);
            return expr.Eval(
                name => throw new ScriptRuntimeException("未定义变量 " + name),
                (name, args) => ScriptRuntime.BuiltinFunction(name, args)).AsNumber();
        }

        private static ScriptOutcome RunScript(ScriptParser.Result result, out FakeHost host,
            Func<MacroAction, ScriptHostResult>? onLeaf = null)
        {
            host = new FakeHost(onLeaf);
            var runtime = new ScriptRuntime(result.Actions, host, CancellationToken.None);
            return runtime.Execute();
        }

        private sealed class FakeHost(Func<MacroAction, ScriptHostResult>? onLeaf) : IScriptHost
        {
            private Func<string, ScriptValue>? _evaluate;

            public List<string> Leaves { get; } = new();
            public List<string> Reports { get; } = new();
            public string LastParam { get; private set; } = string.Empty;

            private Action<string, ScriptValue>? _setVariable;
            public void AttachEvaluator(Func<string, ScriptValue> evaluator) => _evaluate = evaluator;
            public void AttachVariables(Action<string, ScriptValue> setter) => _setVariable = setter;

            public ScriptValue GetVariable(string name) => name.ToLowerInvariant() switch
            {
                "count" or "now" or "tick" or "mouse_x" or "mouse_y" or "screen_w" or "screen_h" => ScriptValue.Number(0),
                _ => throw new ScriptRuntimeException($"未定义的变量「{name}」"),
            };

            public ScriptValue CallFunction(string name, IReadOnlyList<ScriptValue> args)
                => ScriptRuntime.BuiltinFunction(name, args);

            public ScriptHostResult ExecuteLeaf(MacroAction action, CancellationToken token)
            {
                Leaves.Add($"{action.Kind}:{action.Describe()}");
                if (action.Kind is MacroActionKind.FindColor or MacroActionKind.FindImage)
                {
                    _setVariable?.Invoke("found", ScriptValue.Bool(true));
                    _setVariable?.Invoke("found_x", ScriptValue.Number(100));
                    _setVariable?.Invoke("found_y", ScriptValue.Number(200));
                }
                if (_evaluate is not null && action.Kind == MacroActionKind.MouseClick && !string.IsNullOrWhiteSpace(action.ParamA))
                {
                    LastParam = $"{_evaluate(action.ParamA).AsText()},{_evaluate(action.ParamB).AsText()}";
                }
                return onLeaf?.Invoke(action) ?? ScriptHostResult.Continue;
            }

            public void Report(string message) => Reports.Add(message);
        }

        private static void SafetyTests()
        {
            // ---- 功能隔离 ----
            for (var i = 0; i < 5; i++)
            {
                FaultGuard.Run("click-test", () => throw new InvalidOperationException("boom"));
            }

            Check("连点隔离熔断", FaultGuard.IsDisabled("click-test"), "未熔断");
            Check("其它功能不受影响", !FaultGuard.IsDisabled("macro-test"), "macro 被误熔断");
            Check("熔断后跳过执行", !FaultGuard.Run("click-test", () => { }), "仍然执行了");
            FaultGuard.Reset("click-test");
            Check("手动可恢复", !FaultGuard.IsDisabled("click-test"), "仍处于熔断");

            Check("正常执行返回 true", FaultGuard.Run("ok-test", () => { }), "返回 false");
            Check("异常不会抛出", !FaultGuard.Run("throw-test", () => throw new Exception("x")), "未捕获");

            for (var i = 0; i < 20; i++) FaultGuard.Register("never", new Exception("x"), 0);
            Check("maxFailures=0 永不熔断", !FaultGuard.IsDisabled("never"), "被熔断");

            // ---- 安全解包 ----
            var dir = Path.Combine(AppContext.BaseDirectory, "safepkg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var good = Path.Combine(dir, "good.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(good, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "a.json", "{}");
                    WriteEntry(zip, "manifest.txt", "ok");
                }
                var out1 = Path.Combine(dir, "out1");
                var okZip = SafePackage.TryExtract(good, out1, out var e1);
                Check("正常包可解压", okZip && File.Exists(Path.Combine(out1, "a.json")), e1 ?? "文件缺失");

                var traversal = Path.Combine(dir, "t.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(traversal, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "../evil.json", "{}");
                }
                Check("拒绝路径穿越", !SafePackage.TryExtract(traversal, Path.Combine(dir, "o2"), out var e2), "被接受");

                var subdir = Path.Combine(dir, "s.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(subdir, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "sub/a.json", "{}");
                }
                Check("拒绝子目录", !SafePackage.TryExtract(subdir, Path.Combine(dir, "o3"), out _), "被接受");

                var exe = Path.Combine(dir, "x.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(exe, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "evil.exe", "MZ");
                }
                Check("拒绝可执行文件", !SafePackage.TryExtract(exe, Path.Combine(dir, "o4"), out _), "被接受");

                var empty = Path.Combine(dir, "e.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(empty, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "empty/", string.Empty);
                }
                Check("拒绝空包", !SafePackage.TryExtract(empty, Path.Combine(dir, "o5"), out _), "被接受");

                // 截图目录：允许 screenshots/*.png，拒绝其它子目录 / 非图片 / 穿越
                var shots = Path.Combine(dir, "shots.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(shots, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "m.json", "{}");
                    WriteEntry(zip, "screenshots/tpl.png", "PNGDATA");
                }
                var out6 = Path.Combine(dir, "o6");
                Check("允许 screenshots 图片",
                    SafePackage.TryExtract(shots, out6, out var e6) && File.Exists(Path.Combine(out6, "screenshots", "tpl.png")),
                    e6 ?? "文件缺失");

                var otherDir = Path.Combine(dir, "other.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(otherDir, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "other/a.png", "x");
                }
                Check("拒绝其它子目录", !SafePackage.TryExtract(otherDir, Path.Combine(dir, "o7"), out _), "被接受");

                var badImg = Path.Combine(dir, "badimg.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(badImg, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "screenshots/a.exe", "MZ");
                }
                Check("截图目录拒绝非图片", !SafePackage.TryExtract(badImg, Path.Combine(dir, "o8"), out _), "被接受");

                var traversalShot = Path.Combine(dir, "ts.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(traversalShot, System.IO.Compression.ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "screenshots/../../evil.png", "x");
                }
                Check("截图目录拒绝穿越", !SafePackage.TryExtract(traversalShot, Path.Combine(dir, "o9"), out _), "被接受");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void WriteEntry(System.IO.Compression.ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name);
            using var stream = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(content);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                Console.WriteLine($"[PASS] {name}");
                return;
            }

            _failed++;
            Console.WriteLine($"[FAIL] {name} -> {detail}");
        }
    }
}


