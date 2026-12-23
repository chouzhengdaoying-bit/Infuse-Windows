using Luma.Infrastructure;
using Microsoft.Graphics.Canvas;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;

namespace Luma.App;

// Win2D glass follows the same physical display adapter as video. XAML and
// desktop composition retain their Windows-managed device ownership.
internal static class UiCanvasDevice
{
    // Artwork can ask for a device on a worker. Serialize lazy creation with
    // display selection so it cannot publish an obsolete adapter after a move.
    private static readonly object gate=new();
    private static CanvasDevice? current;
    private static DisplayAdapter? selected;
    private static bool needsRebind;
    public static string? AdapterLuid
    {
        get{lock(gate)return current==null?null:selected?.Luid;}
    }
    public static CanvasDevice Current
    {
        get
        {
            if(Volatile.Read(ref current) is {} ready)return ready;
            lock(gate)
            {
                if(current!=null)return current;
                needsRebind=true;
                return Install(selected);
            }
        }
    }
    public static bool Select(DisplayAdapter? adapter)
    {
        if(adapter==null)return false;
        lock(gate)
        {
            if(current==null||selected?.LuidLow!=adapter.LuidLow||selected.LuidHigh!=adapter.LuidHigh)
                Install(adapter);
            else if(!needsRebind)return false;
            needsRebind=false;
            return true;
        }
    }
    private static CanvasDevice Install(DisplayAdapter? adapter)
    {
        var next=adapter!=null?Create(adapter):CanvasDevice.GetSharedDevice();
        next.DeviceLost+=OnDeviceLost;
        selected=adapter;
        Volatile.Write(ref current,next);
        return next;
    }
    // A raw DirectComposition HRESULT does not automatically notify Win2D.
    // Never discard a newer device that a move to another display installed.
    internal static bool RetireIfLost(CanvasDevice? failed,int hr)
    {
        if(failed==null||!ReferenceEquals(Volatile.Read(ref current),failed))return false;
        var dxgiLoss=unchecked((uint)hr) is 0x887A0005 or 0x887A0006 or 0x887A0007 or 0x887A0020;
        var confirmed=false;
        try{confirmed=failed.IsDeviceLost(hr);}
        catch(Exception ex)when(ex is COMException or ObjectDisposedException){}
        if(!(dxgiLoss||confirmed)||!ReferenceEquals(Interlocked.CompareExchange(ref current,null,failed),failed))return false;
        // The removed object may be the compositor instead of the Win2D
        // device. A live Win2D device rejects RaiseDeviceLost in that case.
        if(!confirmed)return true;
        try{failed.RaiseDeviceLost();}
        catch(Exception ex)when(ex is COMException or ObjectDisposedException or ArgumentException)
        {StartupTrace.Mark("ui-device-lost-notify-failed",new{ex.HResult});}
        return true;
    }
    private static void OnDeviceLost(CanvasDevice sender,object args)
    {
        // An event from an old device can arrive after the new one is live.
        Interlocked.CompareExchange(ref current,null,sender);
    }
    private static CanvasDevice Create(DisplayAdapter target)
    {
        nint factory=0,adapter=0,device=0,context=0,dxgi=0,inspectable=0;
        try
        {
            var factoryId=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref factoryId,out factory));
            for(uint index=0;;index++)
            {
                if(Method<EnumAdapter>(factory,12)(factory,index,out var candidate)<0)break;
                if(Method<GetDescription>(candidate,8)(candidate,out var desc)>=0&&desc.Id.Low==target.LuidLow&&desc.Id.High==target.LuidHigh){adapter=candidate;break;}
                Marshal.Release(candidate);
            }
            if(adapter==0)throw new InvalidOperationException("Display GPU is no longer available");
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(adapter,0,0,0x20,0,0,7,out device,out _,out context));
            var deviceId=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device,ref deviceId,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out inspectable));
            using var wrapped=WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            return CanvasDevice.CreateFromDirect3D11Device(wrapped);
        }
        finally{foreach(var pointer in new[]{inspectable,dxgi,context,device,adapter,factory})if(pointer!=0)Marshal.Release(pointer);}
    }
    private static T Method<T>(nint pointer,int slot)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer),slot*nint.Size));
    [StructLayout(LayoutKind.Sequential)]private struct Luid{public uint Low;public int High;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct Description{[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Name;public uint Vendor,Device,Subsystem,Revision;public nuint VideoMemory,SystemMemory,SharedMemory;public Luid Id;}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int EnumAdapter(nint self,uint index,out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetDescription(nint self,out Description result);
    [DllImport("dxgi.dll")]private static extern int CreateDXGIFactory1(ref Guid iid,out nint factory);
    [DllImport("d3d11.dll")]private static extern int D3D11CreateDevice(nint adapter,uint type,nint software,uint flags,nint levels,uint count,uint sdk,out nint device,out uint level,out nint context);
    [DllImport("d3d11.dll")]private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device,out nint inspectable);
}
