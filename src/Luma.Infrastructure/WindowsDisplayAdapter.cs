using System.Runtime.InteropServices;

namespace Luma.Infrastructure;

public sealed record DisplayAdapter(string Display,string Name,uint Vendor,uint LuidLow,int LuidHigh)
{
    // Stable for the life of an adapter in the current Windows boot.
    public Luma.Core.GpuAdapter Adapter => new(Name, "DXGI:"+Luid, string.Empty, Vendor==0x10de);
    public string Luid => $"{LuidHigh:x8}{LuidLow:x8}";
}

// Resolve the physical display target's adapter LUID. Installed-GPU order and
// the application's Windows graphics preference do not identify its connector.
public static class WindowsDisplayAdapter
{
    public static DisplayAdapter? ForWindow(nint window)
    {
        if(!OperatingSystem.IsWindows()||window==0)return null;
        var monitor=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
        return GetMonitorInfo(MonitorFromWindow(window,2),ref monitor)?FindAll().FirstOrDefault(x=>x.Display.Equals(monitor.Device,StringComparison.OrdinalIgnoreCase)):null;
    }
    public static string? DisplayAt(int x,int y)
    {
        if(!OperatingSystem.IsWindows())return null;
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
        return GetMonitorInfo(MonitorFromPoint(new(x,y),0),ref info)?info.Device:null;
    }
    public static IReadOnlyList<DisplayAdapter> FindAll()
    {
        var result=new List<DisplayAdapter>();if(!OperatingSystem.IsWindows())return result;
        nint factory=0;
        try
        {
            var iid=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if(CreateDXGIFactory1(ref iid,out factory)<0)return result;
            var names=new Dictionary<Luid,(string Name,uint Vendor)>();
            for(uint index=0;;index++)
            {
                if(Method<EnumAdapter>(factory,12)(factory,index,out var adapter)<0)break;
                try{if(Method<GetDescription>(adapter,8)(adapter,out var desc)>=0)names[desc.Id]=(desc.Name,desc.Vendor);}
                finally{Marshal.Release(adapter);}
            }
            for(var attempt=0;attempt<3;attempt++)
            {
                if(GetDisplayConfigBufferSizes(2,out var count,out var modes)!=0)return result;
                var paths=new DisplayPath[count];var modeBuffer=Marshal.AllocHGlobal(checked((int)Math.Max(1,modes)*64));
                try
                {
                    var status=QueryDisplayConfig(2,ref count,paths,ref modes,modeBuffer,0);
                    if(status==122)continue;
                    if(status!=0)return result;
                    for(var i=0;i<count;i++)
                    {
                        var path=paths[i];var source=new SourceName{Type=1,Size=(uint)Marshal.SizeOf<SourceName>(),Id=path.Source.Adapter,SourceId=path.Source.Id,Name=""};
                        if(DisplayConfigGetDeviceInfo(ref source)!=0||!names.TryGetValue(path.Target.Adapter,out var gpu))continue;
                        // DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL.
                        // Do not hide wired USB displays or the laptop panel.
                        if(path.Target.Technology==17||gpu.Name.Contains("Virtual Display",StringComparison.OrdinalIgnoreCase)||
                           gpu.Name.Contains("Indirect Display",StringComparison.OrdinalIgnoreCase))continue;
                        result.Add(new(source.Name,gpu.Name.Trim(),gpu.Vendor,path.Target.Adapter.Low,path.Target.Adapter.High));
                    }
                    break;
                }
                finally{Marshal.FreeHGlobal(modeBuffer);}
            }
        }
        catch(Exception ex) when(ex is COMException or DllNotFoundException or EntryPointNotFoundException or OverflowException){ }
        finally{if(factory!=0)Marshal.Release(factory);}
        return result;
    }
    private static T Method<T>(nint p,int slot) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p),slot*nint.Size));
    [StructLayout(LayoutKind.Sequential)]private readonly record struct Luid(uint Low,int High);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct AdapterDescription
    { [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Name;public uint Vendor,Device,Subsystem,Revision;public nuint VideoMemory,SystemMemory,SharedMemory;public Luid Id; }
    [StructLayout(LayoutKind.Sequential)]private struct SourceInfo{public Luid Adapter;public uint Id,Mode,Flags;}
    [StructLayout(LayoutKind.Sequential)]private struct TargetInfo{public Luid Adapter;public uint Id,Mode,Technology,Rotation,Scaling,RefreshNumerator,RefreshDenominator,Scanline,Available,Flags;}
    [StructLayout(LayoutKind.Sequential)]private struct DisplayPath{public SourceInfo Source;public TargetInfo Target;public uint Flags;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct SourceName{public uint Type,Size;public Luid Id;public uint SourceId;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct MonitorInfo{public int Size,Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int EnumAdapter(nint self,uint index,out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetDescription(nint self,out AdapterDescription description);
    [DllImport("dxgi.dll")]private static extern int CreateDXGIFactory1(ref Guid iid,out nint factory);
    [DllImport("user32.dll")]private static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
    [DllImport("user32.dll")]private static extern int QueryDisplayConfig(uint flags,ref uint paths,[Out]DisplayPath[] path,ref uint modes,nint mode,nint topology);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
    [StructLayout(LayoutKind.Sequential)]private readonly record struct Point(int X,int Y);
    [DllImport("user32.dll")]private static extern nint MonitorFromPoint(Point point,uint flags);
    [DllImport("user32.dll")]private static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW",CharSet=CharSet.Unicode)]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
}
