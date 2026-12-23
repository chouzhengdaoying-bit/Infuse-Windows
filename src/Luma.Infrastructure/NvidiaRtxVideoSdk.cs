using System.Runtime.InteropServices;
using Luma.Core;
namespace Luma.Infrastructure;

// The optional SDK module shares the renderer's D3D11 device. Reading its
// atomic status never waits on the GPU or an NGX operation.
internal static class NvidiaRtxVideoSdk
{
    internal static string ModulePath=>Path.Combine(AppContext.BaseDirectory,"NativeTools","mpv","winfuse-rtx.dll");
    [StructLayout(LayoutKind.Sequential)]
    internal struct Status
    {
        public uint Size,Active,Error,Reserved;
        public ulong VsrFrames,HdrFrames;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetStatus(ref Status status);
    private static readonly Lazy<GetStatus> read=new(()=>
        Marshal.GetDelegateForFunctionPointer<GetStatus>(NativeLibrary.GetExport(LoadModule(ModulePath),"WinfuseRtxGetStatus")));
    internal static nint LoadModule(string path)
    {
        // Resolve dynamic FFmpeg/libplacebo imports alongside libmpv, without
        // adding writable directories to the process-wide DLL search path.
        var module=LoadLibraryEx(path,0,0x1100);
        if(module==0)throw new DllNotFoundException($"无法加载播放组件 {Path.GetFileName(path)}（Windows {Marshal.GetLastWin32Error()}）。");
        return module;
    }
    private static readonly Lazy<nint[]> featureModules=new(()=>new[]{"cudart64_12.dll","NVCVImage.dll","nvngxruntime.dll","NVVideoEffects.dll","nvVFXTrueHDR.dll","nvVFXVideoFrameGeneration.dll"}
        .Select(name=>LoadModule(Path.Combine(AppContext.BaseDirectory,"NativeTools","mpv","vfx",name))).ToArray());
    // Resolve large feature libraries while the library page is idle, rather
    // than doing their DLL imports on the first video frame.
    internal static void Prepare(){_=read.Value;_=featureModules.Value;}
    // On some NGX installations, repeatedly unloading and reloading the
    // versioned video modules leaves driver allocations behind. Keep one
    // ordinary loader reference per already mapped video module for this
    // process, just like the shipped effect libraries. Never load by path,
    // inspect files on disk, hold an SDK feature or keep a GPU device alive.
    private static readonly object modelGate=new();
    private static readonly Dictionary<string,nint> videoModules=new(StringComparer.OrdinalIgnoreCase);
    internal static void RetainLoadedVideoModules()
    {
        if(!OperatingSystem.IsWindows())return;
        lock(modelGate)
        {
            if(videoModules.Count==3)return;
            try
            {
                var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"NVIDIA","NGX","models")+Path.DirectorySeparatorChar;
                if(!Path.IsPathFullyQualified(root))return;
                using var process=System.Diagnostics.Process.GetCurrentProcess();
                foreach(System.Diagnostics.ProcessModule module in process.Modules)
                {
                    var path=module.FileName;
                    if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".bin",StringComparison.OrdinalIgnoreCase))continue;
                    var parts=path[root.Length..].Split(Path.DirectorySeparatorChar);
                    if(parts.Length!=5||!parts[1].Equals("versions",StringComparison.OrdinalIgnoreCase)||
                        !parts[3].Equals("files",StringComparison.OrdinalIgnoreCase)||!uint.TryParse(parts[2],out _))continue;
                    var model=parts[0].ToLowerInvariant();
                    if(model is not ("dlisp" or "truehdr" or "vsr")||videoModules.ContainsKey(model))continue;
                    // Full paths disambiguate identically named NGX binaries.
                    // A concurrent unload simply makes the lookup fail.
                    if(GetModuleHandleExW(0,path,out var handle))videoModules.Add(model,handle);
                }
            }
            catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                // Optional optimization. Always allow the renderer to shut down.
            }
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool GetModuleHandleExW(uint flags,string moduleName,out nint module);

    internal static Status Read()
    {
        var value=new Status{Size=(uint)Marshal.SizeOf<Status>()};
        if(read.Value(ref value)==0)throw new InvalidOperationException("RTX Video 状态接口版本不兼容。");
        return value;
    }
    internal static string Options(VideoEnhancementMode vsr,VideoEnhancementMode hdr,bool displayHdr=false)=>$"vsr={Mode(vsr)},hdr={Mode(hdr)},quality=1,display_hdr={(displayHdr?1:0)}";
    private static int Mode(VideoEnhancementMode mode)=>mode switch{VideoEnhancementMode.Enabled=>1,VideoEnhancementMode.Disabled=>2,_=>0};
    [DllImport("kernel32.dll",EntryPoint="LoadLibraryExW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern nint LoadLibraryEx(string path,nint reserved,uint flags);
}
