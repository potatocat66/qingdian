# 轻点 · QingDian

> 轻量、现代、可脚本化的 Windows 自动化工具：连点 / 宏 / 录制回放。
> A lightweight, modern, scriptable automation tool for Windows.

[English](README.en.md) | **简体中文**

[![build](https://github.com/potatocat66/qingdian/actions/workflows/build.yml/badge.svg)](https://github.com/potatocat66/qingdian/actions/workflows/build.yml)
[![license](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4)](https://github.com/potatocat66/qingdian)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/download)

![主界面](docs/screenshots/click.png)

## 特性

- **5 种点击模式**：单点、双击、长按、左右交替、连点后停顿
- **拟人化抖动**：间隔 ±ms、落点 ±px，围绕起点不累积漂移
- **每个宏独立点击配置**：选中宏自动套用，修改即写回
- **宏系统**：点击 / 等待 / 按键 / 滚轮 / 找色 / 找图 / 调用宏
- **找图**：8 倍金字塔粗筛 + 局部精修 + 多尺度（1.0 / 0.95 / 1.05），全屏 1920×1080 约 1.2 秒
- **脚本语言 v2**：变量、表达式、`if/elif/else`、`while`、`for`、`break/continue`、内置函数，中英双语、行号报错
- **录制回放**：鼠标点击、滚轮、键盘、组合键、鼠标轨迹，轨迹可自动简化
- **托盘后台**：点 × 收进托盘继续响应热键；托盘菜单直接开始/停止
- **故障隔离**：每个功能独立熔断，单个功能异常不影响其它功能
- **配置迁移**：导出/导入 zip（含宏、设置、找图模板）
- **界面多语言**：简体中文 / English（设置页切换，立即生效）
- **新手友好**：首次启动三步引导 + 页头内置帮助
- **Win10 / Win11**：最低 Windows 10 1809，PerMonitorV2 高 DPI

## 截图

| 连点 | 宏 |
|---|---|
| ![](docs/screenshots/click.png) | ![](docs/screenshots/macro.png) |

| 设置 | 录制回放 |
|---|---|
| ![](docs/screenshots/settings.png) | ![](docs/screenshots/record.png) |

## 热键

| 键 | 功能 |
|---|---|
| `F8` | 开始 / 停止连点 |
| `F9` | 开始 / 停止宏 |
| `F12` | 紧急停止（连点 + 宏） |

热键均可在「设置」页自定义；建议避开游戏占用的按键。

## 系统要求

> 使用**免安装版**可跳过本节，无需安装任何运行库。

- Windows 10 1809（build 17763）及以上 / Windows 11（x64）
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download)（x64）
- [Windows App Runtime 1.8](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)

### 安装运行库（首次使用）

**方式一：winget 一条命令**（推荐，Windows 10 1809+ 自带）

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
winget install Microsoft.WindowsAppRuntime.1.8
```

**方式二：手动下载**

1. .NET 10 Desktop Runtime x64：https://dotnet.microsoft.com/download/dotnet/10.0
2. Windows App Runtime 1.8 x64：https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads

> 缺少运行库时的现象：双击没反应，或提示缺少 `Windows App Runtime` / `.NET Desktop Runtime`。
> 安装完成后无需重启，重新双击程序即可。

## 下载

前往 [Releases](https://github.com/potatocat66/qingdian/releases) 选择适合的包：

| 版本 | 文件 | 大小 | 需要安装运行库 |
|---|---|---|---|
| **轻量版（推荐）** | `QingDian-win-x64.zip` | 10.4 MB | 需要（装一次） |
| **免安装版** | `QingDian-win-x64-selfcontained.zip` | 84.2 MB | **不需要** |

- **轻量版**：先按下方「系统要求」安装 .NET 10 Desktop Runtime 与 Windows App Runtime 1.8
- **免安装版**：自带 .NET 与 WinUI 运行时，解压后双击 `WinUIClicker.exe` 即可，适合不想装运行库或换机临时使用

> 仓库内也放了一份轻量版：[`release/QingDian-win-x64-v1.3.0.zip`](release/QingDian-win-x64-v1.3.0.zip)。

## 项目结构

```
qingdian/
├─ src/                  主程序（WinUI 3）
│  ├─ Assets/            应用图标
│  ├─ App.xaml(.cs)      应用入口
│  ├─ MainWindow.xaml(.cs)  主界面与交互
│  ├─ MacroRunner.cs     宏执行引擎（点击/找图/找色）
│  ├─ Recorder.cs        全局输入录制
│  ├─ ScriptParser.cs    脚本 DSL
│  ├─ TrayIcon.cs        托盘图标
│  └─ …                  热键 / 输入注入 / 隔离 / 解包
├─ tests/Harness/        单元测试（24 项断言）
├─ scripts/build.ps1     构建 + 打包脚本
├─ docs/screenshots/     展示图
├─ .github/              CI 与 Issue/PR 模板
└─ README / CHANGELOG / CONTRIBUTING / LICENSE
```

## 构建

```powershell
# 还原 + 编译（框架依赖，推荐）
dotnet build src/WinuiClicker.csproj -c Release -r win-x64

# 产物
src\bin\Release\net10.0-windows10.0.19041.0\win-x64\
```

或使用脚本一键构建并打包：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Zip
```

### 免安装（自包含）构建

目标机器无法安装运行库时，可构建自包含版本：

```powershell
dotnet build src/WinuiClicker.csproj -c Release -r win-x64 `
  -p:SelfContained=true -p:WindowsAppSDKSelfContained=true
```

产物约 **216 MB**（压缩后约 84 MB），解压即用，不需要安装 .NET 与 Windows App Runtime。

> 注意：WinUI 3 项目**不要**用 `dotnet publish`（会缺 `.xbf` / `.pri` 导致启动崩溃），
> 直接使用 `dotnet build` 的输出目录即可。

## 测试

```powershell
dotnet run --project tests/Harness/Harness.csproj -c Release
```

覆盖脚本解析、功能隔离、安全解包共 24 项断言（无需 GUI 环境）。



## 与同类工具对比

| 能力 | 轻点 | OP / GS Auto Clicker | 智点精灵 | AutoHotkey |
|---|---|---|---|---|
| 开源免费 | ✅ MIT | ✅（部分免费） | ❌ 付费版 | ✅ GPL |
| 下载体积 | ✅ 10.4 MB | ✅ < 5 MB | ❌ 248 MB | ✅ ~5 MB |
| 现代图形界面 | ✅ WinUI 3 | ⚠️ 老旧 Win32 | ✅ | ❌ 以脚本为主 |
| 连点 / 热键 / 托盘 | ✅ | ✅ | ✅ | ✅ |
| 宏与录制回放 | ✅ | ⚠️ 部分 | ✅ | ✅ |
| 脚本变量 / 条件 / 循环 | ✅ | ❌ | ❌ 固定动作 | ✅ 完整语言 |
| 找图 / 找色可参与条件判断 | ✅ | ❌ | ⚠️ 仅动作级 | 需插件 |
| 配置导出 / 导入 | ✅ | ❌ | ⚠️ | 手动 |
| 多语言界面 | ✅ 中/英，切换即时生效 | ❌ | ❌ | ❌ |
| 功能级故障隔离 | ✅ | ❌ | ❌ | ⚠️ 部分 |
| 首次启动引导 / 内置帮助 | ✅ | ❌ | ❌ | ❌ |

**定位**：介于「简单连点器」和「AutoHotkey」之间——开箱即用的图形界面，同时具备可编程的脚本能力。
## 脚本语言

宏的「脚本…」里支持一套迷你语言（关键字中英文均可，`#` 或 `//` 注释）：

```text
set total = 0
for i = 1 to 5
  set total = total + i
end

while total < 20
  click (random(0, 1920)) (random(0, 1080)) left
  set total = total + 1
end

if total >= 20
  log "完成，总计 " + total
else
  log "未完成"
end
```

- **变量**：`set x = 表达式`（也支持 `+= -= *= /=`、`$x` 写法）
- **表达式**：`+ - * / %`、比较、`&& || !`、括号、字符串拼接
- **条件**：`if / elif / else … end`
- **循环**：`while … end`、`for i = 1 to 10 [step 2] … end`、`loop 5 … end`
- **跳转**：`break` / `continue`
- **内置函数**：`random randomf abs min max round floor ceil sqrt pow len upper lower contains str num`
- **内置变量**：`mouse_x mouse_y screen_w screen_h now tick count found found_x found_y`
- **找图找色**：`findcolor #12AB34 10 2000`、`findimage "Data/shots/a.png" 0.9`，结果写入 `found/found_x/found_y` 供 `if` 判断
- **命令参数可写表达式**：`click (x + 10) (y * 2) left`、`wait 0.5 + 0.2`
- **安全限制**：单脚本 ≤ 20 万字符、≤ 2 万个动作；死循环会被步数/次数上限自动停止
## 兼容性

- **以管理员运行的程序**：Windows UIPI 限制，需要点「以管理员身份重启」后再操作
- **老程序/老游戏**：如不响应点击，可打开「旧版点击兼容」（改用 `mouse_event`）
- **反作弊游戏**：内核级保护可能拦截所有用户态输入模拟，本项目不提供绕过

## 已知限制

- 多尺度找图仅覆盖 ±5% 缩放
- 找图速度仍慢于 OpenCV 模板匹配（本项目不引入大体积依赖）
- 进程内隔离无法拦截 `AccessViolation` / 栈溢出等进程级崩溃

## 参与贡献

见 [CONTRIBUTING.md](CONTRIBUTING.md)。欢迎提 Issue、PR、改进文档。

## 免责声明

本工具仅用于合法的自动化场景（测试、重复操作辅助等）。
请遵守目标软件的服务条款与当地法律法规；因使用本工具产生的账号封禁、
数据丢失或其它后果由使用者自行承担。作者不对任何间接损失负责。

## 许可证

[MIT](LICENSE)






