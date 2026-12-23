using System.Runtime.InteropServices;
namespace Luma.Infrastructure;

public record VariableRefreshStatus(bool? Supported,bool? Enabled,bool? Requested,bool? Active,string Display,string? Error=null);
public static class NvidiaVariableRefreshRate
{
    private static readonly Lazy<nint> Library=new(()=>NativeLibrary.Load(Path.Combine(Environment.SystemDirectory,"nvapi64.dll")));
    private static readonly object initializationGate=new();
    private static bool initialized;
    public static VariableRefreshStatus Read(nint window)
    {
        try
        {
            lock(initializationGate)
            {
                // NvAPI_Initialize increments a reference counter on every
                // call. Retain one process-lifetime reference, not one per
                // status poll; retry if a previous initialization failed.
                if(!initialized){Check(Function<Initialize>(0x0150e828)());initialized=true;}
            }
            var monitor=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
            if(!GetMonitorInfo(MonitorFromWindow(window,2),ref monitor))throw new InvalidOperationException("Display monitor unavailable.");
            Check(Function<DisplayId>(0xae457190)(monitor.Device,out var display));
            var info=new VrrInfo{Version=24|(1u<<16)};
            Check(Function<GetVrr>(0xdf8fda57)(display,ref info));
            return FromDriverFlags(info.Flags,monitor.Device);
        }
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or NotSupportedException)
        {return new(null,null,null,null,"",ex.Message);}
    }
    // NVIDIA's current NV_GET_VRR_INFO_V1 defines bits 0..4. Active is the
    // driver's display-mode report (bit 4), not independent scanout proof.
    // The indicator bit (3) and reserved bits never establish activity.
    public static VariableRefreshStatus FromDriverFlags(uint flags,string display)=>new((flags&2)!=0,(flags&1)!=0,(flags&4)!=0,(flags&16)!=0,display);
    private static T Function<T>(uint id)where T:Delegate
    {
        var p=Marshal.GetDelegateForFunctionPointer<Query>(NativeLibrary.GetExport(Library.Value,"nvapi_QueryInterface"))(id);
        if(p==0)throw new NotSupportedException("VRR status unavailable in this NVIDIA driver.");
        return Marshal.GetDelegateForFunctionPointer<T>(p);
    }
    private static void Check(int status){if(status!=0)throw new InvalidOperationException("NVIDIA VRR query: "+status);}
    [StructLayout(LayoutKind.Sequential)]private struct VrrInfo{public uint Version,Flags,Reserved0,Reserved1,Reserved2,Reserved3;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct MonitorInfo
    {public int Size,Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Initialize();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]private delegate int DisplayId([MarshalAs(UnmanagedType.LPStr)]string name,out uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetVrr(uint display,ref VrrInfo info);
    [DllImport("user32.dll")]private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW",CharSet=CharSet.Unicode)]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
}
