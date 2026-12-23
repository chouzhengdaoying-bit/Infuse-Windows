# Winfuse

Winfuse 是一款基于 WinUI、.NET 8 和 Direct3D 11 的 Windows x64 媒体播放器。本分支保存 0.6.63 开发中的源码快照，未发布安装包。

## 目录

- [Winfuse.sln](Winfuse.sln) 包含桌面应用、媒体库、播放控制和测试项目。
- [src](src) 包含界面、本地化、图标、着色器和业务代码。
- [native](native) 包含原生接口、构建脚本、补丁和版本清单。参阅 [D3D11 播放](native/rtx-video/README.md) 和 [NFS](native/nfs/README.md)。
- [tests](tests) 与 [tools](tools) 包含测试项目及构建工具。

## 本机构建

使用 Windows x64、.NET 8 SDK、Windows SDK 和 PowerShell。首次还原 NuGet 包需要联网。可通过 tools/build.ps1 构建应用。

此源码快照不包含原生运行库、第三方 SDK、影片、测试捕获或个人配置。播放和部分测试需要另行准备匹配的原生依赖，在 src/Luma.App/NativeTools 下按项目目录放置 mpv、MediaInfo、Nfs 和 PresentMon 文件。原生组件版本和哈希见 [播放运行库清单](native/rtx-video/runtime-manifest.json)。仅克隆本分支无法直接运行完整播放器。

Trakt 的应用标识和 HTTPS 回调使用占位符。TMDB、OpenSubtitles 等服务需要开发者自行配置。请将配置保存在仓库外，详见[服务配置](docs/SERVICE-SETUP.md)。

## 许可

项目原始代码采用 [GPL-3.0-or-later](LICENSE)。依赖和品牌图形遵循各自的许可，请参阅[第三方说明](docs/THIRD-PARTY-NOTICES.md)和[图标来源](docs/BRAND-ASSETS.md)。
