# Winfuse D3D11 playback

The only compiled graphics backend is D3D11. Normal playback uses mpv gpu;
Dolby Vision uses gpu-next/libplacebo on D3D11, including unprobed sources.
NVIDIA uses NVDEC plus CUDA source processing. Other hardware retains
D3D11VA/software compatibility. No Vulkan/OpenGL fallback or D3D12 option exists.
The physical output adapter is resolved through QueryDisplayConfig and DXGI LUID.
Moving playback between vendors recreates the device and decoder, preserving
position, pause, speed, volume, tracks and the audio endpoint. AMD outputs never
load the NVIDIA enhancement hook or use NVDEC. Owned Win2D surfaces follow that
adapter; Windows retains control over XAML and desktop composition.

Apply mpv-d3d11-only.patch to mpv 3186d369f9. It contains GPU capture,
NVDEC/D3D11 interop, SDK VSR, VFG, Dolby Vision pairing and scheduler changes.
It also contains the shared D3D11 video-glass overlay before Present, used by
both gpu and gpu-next. Region geometry is supplied through bounded exported
interfaces. A persistent same-device GPU texture supplies blur/refraction;
there is no CPU video readback and no second enhancement pass. The output
color space is passed from gpu-next for HDR-correct luminance adaptation.
Context state is preserved around the overlay. With no visible regions,
copying and drawing are skipped. Text-only playback information requests
no glass region and only uses a glyph shadow in the XAML overlay.
The patch reproduces the compiled sources against the bundled upstream tarball.
Apply libplacebo-hdr-hook.patch to ABI 375 (official commit
1dd022687b9ac1dd996855b51433bf770ae76aab). ABI 360 is also retained because
FFmpeg avfilter imports it. Build BOTH libplacebo libraries with D3D11 enabled,
Vulkan/OpenGL disabled, and Shaderc enabled. Shaderc/SPIRV-Cross compile the
D3D11 HLSL shaders and are required even without Vulkan. Original dependency
archives and license notices are retained.

mpv build options:
```
-Dd3d11=enabled -Dcuda-interop=enabled -Dvulkan=disabled -Dgl=disabled
-Degl=disabled -Ddirect3d=disabled -Dd3d9-hwaccel=disabled -Dvaapi=disabled
-Dlibavdevice=disabled -Dcaca=disabled -Dlibmpv=true -Dcplayer=true
```
libplacebo build options (ABI 375 and 360):
```
-Dd3d11=enabled -Dvulkan=disabled -Dvk-proc-addr=disabled
-Dopengl=disabled -Dshaderc=enabled -Dglslang=disabled
```

Build the optional NVIDIA adapters with separately supplied SDK headers:
```powershell
python native/rtx-video/build-hook.py --sdk C:/SDK/RTX_Video_SDK_v1.1.0 --vfx C:/SDK/VideoFX --truehdr C:/SDK/nvvfxtruehdr --vfg C:/SDK/nvvfxvideoframegeneration --cuda-include C:/SDK/CUDA/include --msvc C:/Tools/msvc --mingw C:/Tools/ucrt64 --placebo C:/Build/placebo-prefix --output C:/Build/rtx
```

Build the AMD hook separately (AMF headers 1.5.2 are bundled under dependency-sources):
```powershell
python native/rtx-video/build-amf-hook.py --amf C:/SDK/amf-headers --msvc C:/Tools/msvc --placebo C:/Build/placebo-prefix --output C:/Build/amf --probe
```
`--amf` is the directory containing `AMF/core`. Only AMF/libplacebo headers
are copied into the MSVC include tree. The installed AMD driver supplies
`amfrt64.dll`; the app does not redistribute or load a second vendor's runtime.
AMF HQScaler uses VideoSR 1.0 on the same DX11 device. HDR Mapping explicitly
maps SDR to BT.2020/PQ with 203-nit white, then AMF packs the result to RGB10A2.
It does not reconstruct highlights with AI. Native HDR/Dolby Vision bypass
SDR-to-HDR mapping. Auto requires Windows HDR for that output. The grayscale
probe checks monotonic values and bounded PQ white; physical HDR luminance still
requires an AMD-connected HDR display. Place the libplacebo runtime dependencies
beside the probe or on its process-local PATH before running `amf-probe.exe`.

Eligible SDR: NVDEC -> source TrueHDR -> VFG -> D3D11 SDK VSR -> presentation.
TrueHDR is performed once on originals, including a conversion-only 1x mode
when interpolation is off or speed exceeds 1x. That mode never loads VFG.
Native HDR bypasses TrueHDR. GPU textures remain on the selected adapter:
NVDEC/CUDA planes use persistent D3D11 map/copy/unmap; VSR uses persistent
same-device textures and views. There is no CPU pixel staging in processing.
Reduced glass captures bypass SDK VSR; full-quality screenshots retain it.

Dolby Vision RPU polynomial/MMR/PQ/matrix and matched FEL NLQ reconstruction
runs on CUDA before VFG. Consumed RPU/EL is cleared; output is BT.2020 PQ with
luminance metadata. Without VFG, gpu-next reconstructs native Dolby Vision
on D3D11. Invalid metadata/EL preserves originals and reports the reason.
DV 5/7 FEL/8 real-file color regressions compare against libplacebo reconstruction.
This is HDR10/SDR rendering, without Dolby Vision passthrough or certification.

The deadline scheduler preserves originals, quality and processing resolution.
Requests 2-3x are targets, not guarantees: sustainable/late skips are exposed.
The native 2x/3x selector supplies indexed phases; deadline skips remain exposed.
Pauses/seeks retain models and reset temporal inputs. NVAPI requests VRR/vsync per executable and
disables legacy driver frame generation; it changes no global GPU power setting.
Driver flags are not a substitute for physical scanout measurements.

DLL hashes and build flags are in runtime-manifest.json. All reachable imports
are checked: no Vulkan loader is shipped or imported. Unused avdevice/CACA/OpenAL
DLLs are removed. Upstream disabled Vulkan ABI stubs in libplacebo remain for
FFmpeg ABI compatibility; they provide no Vulkan rendering backend.

0.6.37 validation is recorded in docs/benchmarks/d3d11-only-0637.json.
