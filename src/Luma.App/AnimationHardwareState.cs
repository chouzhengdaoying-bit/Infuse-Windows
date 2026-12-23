using Microsoft.Graphics.Canvas;
using System.Runtime.InteropServices;

namespace Luma.App;

internal static class AnimationHardwareState
{
    public static bool? PluggedIn => GetSystemPowerStatus(out var power) && power.AcLineStatus != 255 ? power.AcLineStatus == 1 : null;

    public static (bool? Discrete, string Name, string? Luid) ReadUiAdapter()
    {
        nint canvas = 0, access = 0, dxgi = 0, adapter = 0, factory = 0, coreAdapter = 0;
        try
        {
            // Query the actual Win2D device used by UI glass, rather than
            // assuming the installed NVIDIA video-decoding adapter renders UI.
            canvas = WinRT.MarshalInspectable<CanvasDevice>.FromManaged(UiCanvasDevice.Current);
            var accessId = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(canvas, ref accessId, out access));
            var deviceId = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Method<GetInterface>(access, 3)(access, ref deviceId, out dxgi));
            Marshal.ThrowExceptionForHR(Method<GetAdapter>(dxgi, 7)(dxgi, out adapter));
            Marshal.ThrowExceptionForHR(Method<GetDesc>(adapter, 8)(adapter, out var desc));
            var factoryId = new Guid("78EE5945-C36E-4B13-A669-005DD11C0F06");
            Marshal.ThrowExceptionForHR(DXCoreCreateAdapterFactory(ref factoryId, out factory));
            var coreId = new Guid("F0DB4C7F-FE5A-42A2-BD62-F2A6CF6FC83E");
            Marshal.ThrowExceptionForHR(Method<GetByLuid>(factory, 4)(factory, ref desc.Luid, ref coreId, out coreAdapter));
            // DXCore IsHardware=11 and IsIntegrated=12 are native one-byte bools.
            Marshal.ThrowExceptionForHR(Method<GetBoolProperty>(coreAdapter, 6)(coreAdapter, 11, 1, out var hardware));
            Marshal.ThrowExceptionForHR(Method<GetBoolProperty>(coreAdapter, 6)(coreAdapter, 12, 1, out var integrated));
            return (hardware != 0 && integrated == 0, desc.Description, $"{desc.Luid.High:x8}{desc.Luid.Low:x8}");
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        { return (null, "", null); }
        finally
        {
            foreach (var pointer in new[] { coreAdapter, factory, adapter, dxgi, access, canvas })
                if (pointer != 0) Marshal.Release(pointer);
        }
    }
    public static int RefreshRate(nint window)
    {
        var device = DisplayDevice(window);
        if (device.Length == 0) return 60;
        var dc = CreateDC("DISPLAY", device, null, 0);
        if (dc == 0) return 60;
        try { var rate = GetDeviceCaps(dc, 116); return rate > 1 ? rate : 60; }
        finally { DeleteDC(dc); }
    }
    public static string DisplayDevice(nint window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
        return GetMonitorInfo(MonitorFromWindow(window, 2), ref info) ? info.Device : "";
    }
    private static T Method<T>(nint pointer, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer), slot * nint.Size));
    [StructLayout(LayoutKind.Sequential)] private struct PowerStatus { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatus; public uint LifeTime, FullLifeTime; }
    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct AdapterDesc
    { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description; public uint Vendor, Device, Subsystem, Revision; public nuint VideoMemory, SystemMemory, SharedMemory; public Luid Luid; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    { public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInterface(nint self, ref Guid iid, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetAdapter(nint self, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDesc(nint self, out AdapterDesc result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetByLuid(nint self, ref Luid luid, ref Guid iid, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBoolProperty(nint self, uint property, nuint size, out byte result);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("dxcore.dll")] private static extern int DXCoreCreateAdapterFactory(ref Guid iid, out nint result);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = CharSet.Unicode)] private static extern nint CreateDC(string driver, string device, string? output, nint mode);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
