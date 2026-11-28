# 预编译包

本目录存放构建好的发布包，方便不想装 SDK 的用户直接下载。

| 文件 | 版本 | 大小 | SHA256 |
|---|---|---|---|
| `QingDian-win-x64-v1.0.0.zip` | v1.0.0 | 10.41 MB | `7fe8a0555c32eabdd62083b071f4ae068ea99ddd2e913594ab2eca67d1b88843` |

## 使用

1. 下载 zip 并解压到任意目录（例如 `D:\Apps\qingdian`）
2. 先安装运行库（只需一次）：

   ```powershell
   winget install Microsoft.DotNet.DesktopRuntime.10
   winget install Microsoft.WindowsAppRuntime.1.8
   ```

   或手动下载 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
   与 [Windows App Runtime 1.8](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)。
3. 运行 `WinUIClicker.exe`

> 缺少运行库时双击无反应或提示缺少 `Windows App Runtime`，装完无需重启。

## 说明

- 这是 **框架依赖** 构建（约 10 MB），不是自包含包
- 配置与宏保存在程序目录 `Data\` 下
- 也可以从 [Releases](https://github.com/potatocat66/qingdian/releases) 下载同一版本
- 校验：`Get-FileHash .\QingDian-win-x64-v1.0.0.zip -Algorithm SHA256`
