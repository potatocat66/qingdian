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
            Check("动作数量=5", ok.Actions.Count == 5, ok.Actions.Count.ToString());
            Check("顺序 0..4", ok.Actions.Select(a => a.Order).SequenceEqual(new[] { 0, 1, 2, 3, 4 }), "order");
            Check("第1个是 Wait 0.5", ok.Actions[0].Kind == MacroActionKind.Wait && Math.Abs(ok.Actions[0].WaitSeconds - 0.5) < 1e-9, ok.Actions[0].Kind.ToString());
            Check("第2个是点击(100,200)", ok.Actions[1].Kind == MacroActionKind.MouseClick && ok.Actions[1].X == 100 && ok.Actions[1].Y == 200 && ok.Actions[1].Operation == "Click", "click");
            Check("第3个是 Ctrl+Shift+S", ok.Actions[2].Kind == MacroActionKind.KeyPress && ok.Actions[2].VirtualKey == 0x53 && ok.Actions[2].Modifiers == 6, $"vk=0x{ok.Actions[2].VirtualKey:X2} mod={ok.Actions[2].Modifiers}");
            Check("循环展开 2 个滚轮", ok.Actions.Count(a => a.Kind == MacroActionKind.MouseScroll) == 2, "scroll count");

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
            Check("嵌套循环展开 6 个", nested.Ok && nested.Actions.Count == 6, $"{nested.Actions.Count} err={string.Join("; ", nested.Errors)}");

            // 7) 导出再解析（往返）
            var export = ScriptParser.Export(ok.Actions);
            var round = ScriptParser.Parse(export);
            Check("导出可被重新解析", round.Ok && round.Actions.Count == ok.Actions.Count, $"count={round.Actions.Count} err={string.Join("; ", round.Errors)}");

            // 8) 循环次数非法
            var zero = ScriptParser.Parse("loop 0\nwait 1\nend");
            Check("循环次数 0 报错", !zero.Ok, "loop0");

            // 9) 中文命令
            var cn = ScriptParser.Parse("等待 1\n点击 5 6 右\n滚轮 上 2\n循环 2\n 按键 空格\n结束");
            Check("中文命令可用", cn.Ok && cn.Actions.Count == 5, $"count={cn.Actions.Count} err={string.Join("; ", cn.Errors)}");
            Check("中文右键=RightClick", cn.Ok && cn.Actions[1].Operation == "RightClick", "right");

            // 10) 组合键非法
            var badKey = ScriptParser.Parse("key ctrl+nosuch");
            Check("非法按键报错", !badKey.Ok, "badkey");

            SafetyTests();

            Console.WriteLine(_failed == 0 ? "ALL_TESTS_PASSED" : $"FAILED={_failed}");
            return _failed == 0 ? 0 : 1;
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
