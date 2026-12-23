# Third-party notices and native build provenance

This branch contains source code and project assets. The following notes describe runtime dependencies and historical builds. Native executables, SDKs, runtime packages and their separate distribution files are excluded from this source snapshot.

All playback now uses D3D11, including Dolby Vision. NVIDIA uses NVDEC, SDK VSR and source CUDA TrueHDR/VFG. Dolby Vision retains gpu-next color processing on D3D11; unknown sources are detected at runtime. Vulkan and OpenGL rendering are disabled in mpv and both libplacebo ABI builds. The Vulkan loader, Vulkan/CUDA bridge, retired driver Smooth Motion branch, D3D12 placeholder and unused avdevice/CACA/OpenAL DLLs are excluded. Shaderc, SPIRV-Cross, CUDA, NVDEC and both libplacebo ABIs are required dependencies and remain.







# 0.6.26 color runtime provenance

libplacebo 7.375.0 is pinned to the official repository commit 1dd022687b9ac1dd996855b51433bf770ae76aab. The corresponding untouched source archive and updated RGB-hook patch are included. Renderer/hook ABI is libplacebo-375.dll; prebuilt FFmpeg avfilter's ABI 360 compatibility module and source archive are also retained. mpv's VFG patch includes enhancement-frame pairing before pixel-changing user filters and the values-only DoviTransform.h ABI.

The CUDA RPU reshape/MMR/PQ/matrix/NLQ implementation follows libplacebo's published equations, with LGPL-2.1-or-later attribution in its source. Dolby's official test clip is used locally for verification and is not bundled. Historical build provenance below does not describe the current renderer.

# Third-party components and build provenance

Winfuse's original source is made available under GPL-3.0-or-later (LICENSE). This preview bundles a GPL-enabled libmpv build; it is not described as LGPL-only. Third-party trademarks and artwork remain with their owners. No Infuse code, icon, SF Symbols font or screenshot-extracted artwork is bundled.

## 0.6.10 native runtime

- libmpv rebuilt from mpv 3186d369f9 with native/rtx-video/mpv-rtx-hook.patch; bundled original source archive retained. mpv has no Git working tree at build time and reports v0.41.0-UNKNOWN.
- FFmpeg 9.0.2 and dynamic runtime dependencies from MSYS2 ucrt64; upstream package database SHA256 validated before extraction. Exact package versions, official download filenames, build source URLs and runtime hashes are in native/rtx-video/runtime-manifest.json. License notices are retained in docs/licenses/mpv-runtime.
- libplacebo 7.360.1 rebuilt with libplacebo-hdr-hook.patch, Vulkan and D3D11; original source archive retained under dependency-sources. Both renderer patches and the original Winfuse hook source are included.
- NVIDIA RTX Video SDK 1.1.0 from the NVIDIA SDK. Optional winfuse-rtx.dll uses the SDK on NVIDIA hardware only. Incorporated release feature modules nvngx_vsr.dll and nvngx_truehdr.dll have valid NVIDIA Corporation signatures. SDK headers, standalone static libraries and sample source are excluded from the distribution. NVIDIA license is retained as docs/licenses/NVIDIA-RTX-Video-SDK-License.pdf. NVIDIA RTX is a trademark of NVIDIA Corporation. Smooth Motion and NVDEC use the installed NVIDIA driver; no driver binaries are shipped.
- This remains a local development preview. A commercial/public release and complete transitive corresponding-source closure have not been claimed. Older build provenance below is retained as historical information.

## Previous libmpv / FFmpeg build

- Windows x86_64 build: shinchiro/mpv-winbuild-cmake, release 20261003.
- Asset: https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261003/mpv-dev-x86_64-20261003-git-3186d369f9.7z
- mpv reports v0.41.0-1092-g3186d369f; source: https://github.com/mpv-player/mpv/tree/3186d369f9
- FFmpeg source revision reported by this build: 98e92563a; source: https://github.com/FFmpeg/FFmpeg/tree/98e92563a
- Builder: https://github.com/shinchiro/mpv-winbuild-cmake/tree/20261003
- License and attribution: NativeTools/mpv/ contains GPL v2, GPL v3 and upstream Copyright.txt. The default builder uses GPL-enabled components. FFmpeg, libass, libplacebo, font libraries, codecs and additional statically linked dependencies have their own licensing terms; the builder package recipes identify their upstreams and configuration.

The source ZIP contains mpv-3186d369f9.tar.gz, ffmpeg-98e92563a.tar.gz and the upstream builder archive under dependency-sources/. These are unmodified upstream sources, not a claim of a bit-for-bit reproducible rebuild. The builder contains moving dependency refs and the binary has other static dependencies; their exact corresponding source closure has not yet been assembled. Before a public binary redistribution, complete that source closure and licensing review. This package is a local development preview, not a completed public release compliance audit.

## Other runtime components

- DiscUtils.Nfs / DiscUtils.Core / DiscUtils.Streams 0.16.13, MIT: https://github.com/DiscUtils/DiscUtils/tree/59d7cadab839c6d8dfcf52f8be5efe6d2ced190f. License retained in docs/licenses/DiscUtils-LICENSE.txt. Used for the standalone read-only NFSv3 source.
- NSec.Cryptography 24.4.0 and libsodium 1.0.19: https://github.com/ektrah/nsec and https://github.com/jedisct1/libsodium. MIT / ISC license and attribution retained in docs/licenses/NSec-LICENSE.txt, NSec-NOTICE.txt and libsodium-LICENSE.txt. Used for Plex's Ed25519 device authentication; the portable package includes libsodium.dll.
- MediaInfo CLI 26.05, BSD-2-Clause: https://mediaarea.net/en/MediaInfo. Upstream LICENSE / ReadMe and its libcurl license are retained in NativeTools/MediaInfo.
- .NET / ASP.NET Core 8.0.31, MIT and third-party notices: https://github.com/dotnet/runtime and https://github.com/dotnet/aspnetcore. Runtime notices copied under docs/licenses.
- Windows App SDK 2.5.1 components: Microsoft.WindowsAppSDK.WinUI 2.3.9 and InteractiveExperiences 2.1.9; upstream redistribution notices: https://github.com/microsoft/WindowsAppSDK. NuGet notices copied under docs/licenses.
- Win2D 1.4.0, MIT: https://github.com/microsoft/Win2D. License retained in docs/licenses/Win2D-LICENSE.txt. Microsoft.Graphics.Canvas native and interop runtime libraries are included.
- Microsoft.Data.Sqlite / SQLitePCLRaw / SQLite: https://github.com/dotnet/efcore, https://github.com/ericsink/SQLitePCL.raw, https://www.sqlite.org/copyright.html. SQLite engine is public domain; managed wrappers retain their respective MIT / Apache licenses.
- OpenCC TSCharacters / TSPhrases dictionary, Apache-2.0: https://github.com/BYVoid/OpenCC. The app uses an independent trie-based conversion implementation; dictionary license retained in docs/OpenCC-LICENSE.txt.
- Dashboard Icons, Apache-2.0, and public service identifiers: docs/BRAND-ASSETS.md / DASHBOARD-ICONS-LICENSE.txt. Service brands belong to their respective owners.

NuGet package metadata in project files gives the selected versions. Windows system fonts are referenced, not distributed. The Winfuse app logo is original generated artwork.

## NFSv4 component (0.6.11)

libnfs commit 7613236464317bee2d9636f087f995148de4db27, https://github.com/sahlberg/libnfs. Shared library LGPL-2.1; generated RPC BSD notices retained in NativeTools/Nfs and docs/licenses. Unmodified corresponding source archive and build script are included in the source ZIP, with compiler/options/hash recorded in native/nfs/manifest.json. The shared DLL may be replaced by a compatible API v2 x64 build.

## PresentMon 2.6.0

Intel / PresentMon contributors, MIT. Limited on-demand display-frame measurement uses the bundled x64 executable. Official release: https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0 . License and third-party notices are included as docs/licenses/PresentMon-LICENSE.txt and docs/licenses/PresentMon-THIRD-PARTY.txt.

## NVIDIA VFX TrueHDR 1.3

VFX SDK Core 1.3.0.0 Windows x64 and TrueHDR 1.3.0.0.
Six required app-local runtime libraries are retained under NativeTools/mpv/vfx;
NVIDIA license / runtime-license PDFs are under docs/licenses/NVIDIA-VFX-TrueHDR.
Official documentation: https://docs.nvidia.com/maxine/vfx/latest/Filters/TrueHDR.html
CUDA 12.8 headers are build inputs only. The optional hook loads CUDA and VFX
from explicit absolute paths and does not modify the process DLL search path.
RTX Video SDK 1.1 remains for VSR; its old HDR feature library is not shipped.

## NVIDIA VFX Video Frame Generation 1.3

Windows x64 feature runtime, Core 1.3.0.0 and CUDA 12.8.
Seven required shared/feature libraries under NativeTools/mpv/vfx; notices
under docs/licenses/NVIDIA-VFX-VFG. SDK headers are build inputs only.
Official documentation: https://docs.nvidia.com/maxine/vfx/latest/Filters/VideoFrameGeneration.html

## AMD Advanced Media Framework headers 1.5.2

AMD / GPUOpen contributors, MIT. The AMD D3D11 hook uses AMF HQScaler VideoSR
1.0 and VideoConverter interfaces from these headers. Header sources and license
are in dependency-sources/AMF-headers-1.5.2.zip; the notice is also retained under
docs/licenses/mpv-runtime/amf-headers/LICENSE. The driver-provided amfrt64.dll is
loaded from System32 and is not redistributed. Winfuse's HDR Mapping shader is
SDR-to-PQ color mapping, not an AMD AI HDR reconstruction feature.
