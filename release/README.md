# 预编译包

本目录存放仓库内置的轻量版发布包；免安装版请从 [Releases](https://github.com/potatocat66/qingdian/releases) 下载。

| 版本 | 文件 | 大小 | 需要运行库 |
|---|---|---|---|
| 轻量版 | `QingDian-win-x64-v1.1.0.zip` | 10.43 MB | 需要（装一次） |
| 免安装版 | `QingDian-win-x64-selfcontained.zip`（Release） | 84.23 MB | 不需要 |

- 轻量版 SHA256：`21f2e2d812ee27452f470b4b229820ac287f35531df4a61c64561859bd7f7214`
- 免安装版 SHA256：`f4b00949457c04729b1f16bf2ae6fb5c432e847c255dc2595a6c5eb9c691cd95`

## 轻量版使用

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

## 免安装版使用

解压后直接运行 `WinUIClicker.exe`，不需要安装任何运行库（自带 .NET 与 WinUI 运行时）。

## 共同说明

- 配置与宏保存在程序目录 `Data\` 下
- 校验：`Get-FileHash .\QingDian-win-x64-v1.1.0.zip -Algorithm SHA256`


