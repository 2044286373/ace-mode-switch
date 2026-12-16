# 第三方依赖

安装包构建脚本使用 WiX Toolset 的 Deployment Tools Foundation（DTF）。仓库不包含 NuGet 缓存或第三方预编译文件。安装包内的自定义操作使用 DTF 运行库。

| NuGet 包 | 版本 | 许可证 |
| --- | --- | --- |
| [WixToolset.Dtf.CustomAction](https://www.nuget.org/packages/WixToolset.Dtf.CustomAction/5.0.2) | 5.0.2 | [Microsoft Reciprocal License](https://licenses.nuget.org/MS-RL) |
| [WixToolset.Dtf.WindowsInstaller](https://www.nuget.org/packages/WixToolset.Dtf.WindowsInstaller/5.0.2) | 5.0.2 | [Microsoft Reciprocal License](https://licenses.nuget.org/MS-RL) |

[WiX Toolset 源码](https://github.com/wixtoolset/wix) · [下载和校验脚本](share/BuildLocations.ps1)

Windows、.NET Framework 和可选的 Windows SDK 签名工具沿用各自的许可。游戏客户端、ACE 驱动和游戏文件不包含在仓库或安装包中。
