# 贡献指南

感谢你愿意改进「轻点」！本文说明如何搭建环境、提交改动。

## 开发环境

| 依赖 | 版本 |
|---|---|
| Windows | 10 1809+ / 11 |
| .NET SDK | 10.0.x |
| Windows App SDK | 1.8（随 NuGet 还原） |
| IDE | Visual Studio 2022+ / Rider / VS Code（可选） |

```powershell
git clone https://github.com/potatocat66/qingdian.git
cd qingdian

dotnet restore src/WinuiClicker.csproj
dotnet build   src/WinuiClicker.csproj -c Release -r win-x64
dotnet run --project tests/Harness/Harness.csproj -c Release
```

> WinUI 3 **不要用** `dotnet publish`（缺少 `.xbf`/`.pri` 会启动崩溃），用 `dotnet build` 的输出目录。

## 目录结构

```
src/            主程序（界面、引擎、录制、托盘、脚本）
tests/Harness/  单元测试（不依赖 GUI）
scripts/        构建/打包脚本
docs/screenshots/  展示图
.github/        CI 与 Issue/PR 模板
```

## 代码结构

以下文件均在 `src/` 下：

| 文件 | 职责 |
|---|---|
| `MainWindow.xaml(.cs)` | 界面与交互（四个页签） |
| `MacroRunner.cs` | 宏执行引擎、找色/找图 |
| `MacroStore.cs` | 宏 JSON 读写与兼容解析 |
| `Recorder.cs` | 全局输入录制（低级钩子） |
| `TrayIcon.cs` | 托盘图标与菜单 |
| `Native.cs` | SendInput / 光标 / 屏幕坐标 |
| `KeyHook.cs` | 全局热键钩子 |
| `ScriptParser.cs` | 脚本 DSL 解析/导出 |
| `FaultGuard.cs` | 功能级故障隔离 |
| `SafePackage.cs` | 导入 zip 的白名单校验 |
| `Settings.cs` | 配置模型与热键名称表 |

## 编码约定

- 目标框架 `net10.0-windows10.0.19041.0`，启用 `Nullable` 与 `ImplicitUsings`
- 4 空格缩进；遵循现有命名（私有字段 `_camelCase`）
- 不引入新依赖，除非能说明必要性并保持轻量
- 界面文案使用简体中文；注释说明"为什么"而不是"做什么"
- 所有可能抛异常的后台入口用 `FaultGuard.Run/RunAsync` 包一层

## 提交前检查

```powershell
dotnet build WinuiClicker.csproj -c Release -r win-x64
dotnet run   --project tests/Harness/Harness.csproj -c Release
```

要求：**0 警告 0 错误**，测试输出 `ALL_TESTS_PASSED`。

## 提交信息

使用 [Conventional Commits](https://www.conventionalcommits.org/)：

```
feat: 新增录制轨迹简化开关
fix: 修复托盘图标重启后丢失
docs: 补充 Win10 兼容说明
refactor: 拆分找图金字塔逻辑
test: 增加解包穿越用例
```

## Pull Request

1. Fork 并新建分支：`feat/xxx`、`fix/xxx`
2. 一个 PR 只做一件事
3. 描述里写清：**问题、方案、验证方式**（截图/日志更佳）
4. CI 必须通过

## 报告问题

使用 [Issue 模板](https://github.com/potatocat66/qingdian/issues/new/choose)，附上：

- 版本号（设置页或 Release 标签）
- Windows 版本
- 复现步骤
- `Data\app.log` 最后 50 行

## 安全

如发现安全问题（例如导入校验绕过、注入风险），请**不要**公开 Issue，直接发邮件或在仓库 Security 页私密报告。
