using System.Runtime.InteropServices;
namespace Luma.Infrastructure;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct GpuGlassRegion(float X,float Y,float Width,float Height,float Radius,float Displacement,float Dispersion,float Blur,float Readability,float ContactWidth=0);
[StructLayout(LayoutKind.Sequential)]
public record struct GpuGlassStats(uint Size,uint Count,ulong Revision,ulong Passes,ulong Draws);

public sealed partial class MpvPlayerController
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetGlassRegions([In] GpuGlassRegion[] regions,int count,int stride);
    private static readonly Lazy<SetGlassRegions?> gpuGlassWriter=new(()=>NativeLibrary.TryGetExport(nativeModule.Value,"WinfuseGlassSetRegionsV2",out var address)?Marshal.GetDelegateForFunctionPointer<SetGlassRegions>(address):null);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct LegacyGlassRegion(float X,float Y,float Width,float Height,float Radius,float Displacement,float Dispersion,float Blur,float Readability);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetLegacyGlassRegions([In] LegacyGlassRegion[] regions,int count,int stride);
    private static readonly Lazy<SetLegacyGlassRegions?> legacyGlassWriter=new(()=>NativeLibrary.TryGetExport(nativeModule.Value,"WinfuseGlassSetRegions",out var address)?Marshal.GetDelegateForFunctionPointer<SetLegacyGlassRegions>(address):null);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetGlassStats(ref GpuGlassStats stats);
    private static readonly Lazy<GetGlassStats?> gpuGlassReader=new(()=>NativeLibrary.TryGetExport(nativeModule.Value,"WinfuseGlassGetStats",out var address)?Marshal.GetDelegateForFunctionPointer<GetGlassStats>(address):null);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GlassProbe(int request);
    private static readonly Lazy<GlassProbe?> glassProbe=new(()=>
        NativeLibrary.TryGetExport(nativeModule.Value,"WinfuseGlassProbe",out var address)
            ?Marshal.GetDelegateForFunctionPointer<GlassProbe>(address):null);
    public int CheckGpuGlass(bool request=false)=>glassProbe.Value?.Invoke(request?1:0)??-3;
    public int GpuGlassApiVersion=>gpuGlassWriter.Value!=null?2:legacyGlassWriter.Value!=null?1:0;
    public bool SupportsGpuGlass=>GpuGlassApiVersion>0;
    // Send the present request to this client's own VO. Setting an unchanged
    // video option does not reliably redraw a still frame on either renderer.
    public async Task RedrawPausedGlassAsync()
    {
        if(!SupportsGpuGlass)return;
        try{await CommandAsync("winfuse-glass-redraw").ConfigureAwait(false);}
        catch(InvalidOperationException)
        {
            // An older optional runtime has no redraw command. Keep playback
            // alive and leave the next natural presentation to pick it up.
        }
    }
    public bool SetGpuGlassRegions(GpuGlassRegion[] regions)
    {
        if(gpuGlassWriter.Value is {} writer)return writer(regions,regions.Length,Marshal.SizeOf<GpuGlassRegion>())==1;
        var legacy=regions.Select(x=>new LegacyGlassRegion(x.X,x.Y,x.Width,x.Height,x.Radius,x.Displacement,x.Dispersion,x.Blur,x.Readability)).ToArray();
        return legacyGlassWriter.Value?.Invoke(legacy,legacy.Length,Marshal.SizeOf<LegacyGlassRegion>())==1;
    }
    public GpuGlassStats? GpuGlassDiagnostics{get{var stats=new GpuGlassStats((uint)Marshal.SizeOf<GpuGlassStats>(),0,0,0,0);return gpuGlassReader.Value?.Invoke(ref stats)==1?stats:null;}}
}
