using System.Runtime.InteropServices;
using Luma.Infrastructure;

namespace Luma.App;

// Sample only at QA checkpoints. DXGI reports usage charged to this process
// on the selected adapter. A missing query is not a measurement of zero.
internal static class VideoMemoryAudit
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Usage { public ulong Budget,Current,Available,Reserved; }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid,out nint factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapter(nint factory,long luid,ref Guid iid,out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Query(nint adapter,uint node,uint segment,out Usage usage);
    private static T Method<T>(nint value,int index) where T:Delegate=>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value),index*nint.Size));

    internal static double? LocalMiB(DisplayAdapter output)
    {
        if(!OperatingSystem.IsWindows())return null;
        nint factory=0,adapter=0;
        try
        {
            // IDXGIFactory4::EnumAdapterByLuid and IDXGIAdapter3::QueryVideoMemoryInfo.
            var factoryId=new Guid("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
            var adapterId=new Guid("645967a4-1392-4310-a798-8053ce3e93fd");
            var luid=((long)output.LuidHigh<<32)|output.LuidLow;
            if(CreateDXGIFactory1(ref factoryId,out factory)<0||
               Method<EnumAdapter>(factory,26)(factory,luid,ref adapterId,out adapter)<0||
               Method<Query>(adapter,14)(adapter,0,0,out var usage)<0)return null;
            return usage.Current/1048576d;
        }
        catch(Exception ex) when(ex is COMException or DllNotFoundException or EntryPointNotFoundException){return null;}
        finally{if(adapter!=0)Marshal.Release(adapter);if(factory!=0)Marshal.Release(factory);}
    }
}
