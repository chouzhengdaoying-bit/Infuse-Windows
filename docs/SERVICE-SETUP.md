# 来源与同步配置

服务账号凭据使用 Windows PasswordVault。应用配置由开发者在本地提供。

## 原生网盘

“设置 → 新增文件来源”中 Google Drive、Dropbox、OneDrive、Box、pCloud、Yandex.Disk、阿里云盘、百度网盘可选择原生授权，或继续使用同步目录 / WebDAV。输入该服务注册应用的 Client ID；要求 confidential client 的服务还需 Client Secret。也可在独立字段输入自己已有的 Access Token。浏览器授权后回到 Winfuse，选择 / 输入目录并扫描。没有固定分发一套其他应用的私有凭据。

授权回调地址为 `http://127.0.0.1:53682/callback`。服务后台应按其应用类型登记该地址；Google 桌面应用使用服务允许的 loopback 回调。授权监听只运行在本机，五分钟超时，检查随机 state；支持的服务使用 PKCE。注册类型、审核和测试用户限制由服务决定，不能仅靠填入随意的 Client ID 绕过。

| 服务 | 目录 / 授权要求 | 官方资料 |
|---|---|---|
| Google Drive | 空目录为 root，或填写文件夹 ID；Drive 只读授权；桌面应用 / 测试用户与 scope 配置 | [桌面 OAuth](https://developers.google.com/identity/protocols/oauth2/native-app)、[Drive API](https://developers.google.com/drive/api/reference/rest/v3) |
| Dropbox | 空目录为授权根；read metadata / content，递归分页；权限仍受应用文件范围限制 | [开发者指南](https://www.dropbox.com/developers/reference/getting-started) |
| OneDrive | 空目录为当前用户 drive root，或 item ID；Files.Read、offline_access，登录类型需允许对应账号 | [文件内容 API](https://learn.microsoft.com/en-us/graph/api/driveitem-get-content?view=graph-rest-1.0) |
| Box | 根目录 ID 为 0，或文件夹 ID；需要该应用配置的 client secret 与回调 | [OAuth 应用配置](https://github.com/box/developer.box.com/blob/main/content/guides/authentication/oauth2/oauth2-setup.md) |
| pCloud | 根目录 ID 为 0；授权回调确定美国 / 欧洲 API。已有 token 时选择对应区域 | [OAuth](https://docs.pcloud.com/methods/oauth_2.0/authorize.html) |
| Yandex.Disk | 默认 disk:/，也可填写路径；cloud_api:disk.read | [Disk API](https://yandex.com/dev/disk-api/doc/en/)、[OAuth](https://yandex.com/dev/id/doc/en/concepts/ya-oauth-intro) |

扫描只列举视频与必要文件属性，媒体 URL 保持稳定身份。打开影片或下载时重新获取授权下载链接；签名 CDN URL 不存进媒体库，也不携带账户认证 header。影片仍由 libmpv 直接读取，网络速度与来源是否支持字节范围会影响预览和跳转。

0.6.45 已移除未原生接入的 MEGA、115、光鸭新增入口。已有同步目录 / WebDAV 来源保留兼容读取；仍可通过通用本地文件夹或 WebDAV 添加这类路径。

阿里云盘使用开放平台应用的 OAuth，读取用户、文件列表及下载 URL，目录输入 file ID；百度网盘使用 basic / netdisk 授权，目录填路径，下载链接仅允许百度域名并携带必要访问凭据。123 云盘不使用浏览器 OAuth，填写开放平台 Client ID / Secret，由应用换取 access token，到期重新获取；目录输入文件夹 ID。三家真实账号均未验收，应用权限 / 平台配额会影响实际播放。

## Plex / Emby Connect / Jellyfin

Plex 入口可选择浏览器账号授权并发现服务器，或直接填写地址与服务器 token。授权使用强 PIN 和临时 Ed25519 设备密钥，发现时保留每台服务器的独立 token，优先尝试本地非 relay 地址。[Plex 官方接口资料](https://developer.plex.tv/pms/)

Emby Connect 使用自己的 Connect 账号登录，列出该账号可见服务器并交换为服务器本地访问凭据；也可以直接连接 Emby 地址。Jellyfin 使用服务器地址与账号 / token，没有借用 Emby 云账号。[Emby Connect](https://github.com/mediabrowser/emby/wiki/Emby-Connect)

“播放设置 → 服务器播放方式”选择自动、直放或转码，“转码码率”提供 8 / 20 / 40 Mbps。Jellyfin / Emby 通过 PlaybackInfo 协商；Plex 自动使用直接播放，转码需显式选择。HLS 播放关闭后请求清理对应会话。转码需要服务器权限与实际可用编码器，强制直放失败会明确报错。接口测试使用夹具，真实服务器、远程带宽和音轨 / 字幕在转码流中的选择仍待端到端验收。

## 独立 NFS

填写 `nfs://服务器/导出路径`，例如 `nfs://nas/volume1/Film`，并按服务器导出权限填写 UID / GID；默认 65534。独立客户端只读，来源页选择 NFSv3 或 NFSv4（v4.0）；无需 Windows 先挂载。旧来源默认 NFSv3。v4 地址按服务器的 NFSv4 根命名空间填写；当前未实现 NFSv4.1/4.2 特性。播放通过仅监听 127.0.0.1 的临时 URL 提供字节范围，每次请求打开只读流，最多两个并发请求，关闭播放使 URL 失效。下载同样只读复制。

已测试 localhost GET / HEAD / Range 和 URL 撤销，NFSv4 原生组件加载及关闭端口的失败释放也通过，未连接真实 NAS 验证 portmapper / mount / NFS RPC、权限、超时与性能。网络导出需允许此电脑访问。协议依据：[NFSv3 RFC 1813](https://datatracker.ietf.org/doc/html/rfc1813)。

## Trakt

在 Trakt 注册自己的应用，在本地副本的 src/Luma.Infrastructure/TraktPkce.cs 配置 ClientId 和 RedirectUri。回调必须为与注册内容一致的 HTTPS 地址。此分支使用示例值。

授权使用 PKCE 和一次性 state。请勿提交授权码、令牌或其他账号信息。


## TMDB / OpenSubtitles

这两个服务都需要自行提供应用配置。

将 TMDB 和 OpenSubtitles 的应用配置 JSON 保存在项目以外，运行 tools/build.ps1 时以 -ServiceKeys 参数指定文件。请勿上传配置文件或内嵌凭据的二进制文件。

## iCloud

尚未接入。需要在 Apple 开发者网站创建自己的 iCloud 容器，配置容器 ID、Web Services、允许的登录来源与数据结构。Winfuse 无法访问 Firecore 的私有容器，不能直接同步 Infuse 的私有数据。
