using System.Runtime.InteropServices;
namespace Luma.App;
internal sealed class NativeVideoHost : IDisposable
{
    public nint Handle { get; private set; }
    private readonly nint owner;
    internal bool IsOwnedPopup=>owner!=0;
    private static readonly Lazy<ushort> windowClass=new(RegisterVideoClass);
    private static readonly WindowProc windowProc=RenderOnlyWindowProc;
    private (int X,int Y,int Width,int Height)? bounds;
    public NativeVideoHost(nint parent,bool ownedPopup=false,bool inputPassthrough=false)
    {
        owner=ownedPopup?parent:0;
        _=windowClass.Value;
        // Render-only owned video must never activate over the XAML control
        // popup when clicked. Otherwise keys and pointer input get trapped in
        // the native surface after controls auto-hide.
        Handle=CreateWindowEx(inputPassthrough?0x00080020u:ownedPopup?0x08000080u:0,"WinfuseVideoSurface","",ownedPopup?0x84000000u:parent==0?0x00CF0000u:inputPassthrough?0x50000000u:0x58000000u,0,0,1,1,parent,0,GetModuleHandle(null),0);
        if(Handle==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        if(inputPassthrough&&!SetLayeredWindowAttributes(Handle,0,255,2))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Resize(int x,int y,int width,int height)
    {
        if(Handle==0)return;
        var point=new Point{X=x,Y=y};if(owner!=0)ClientToScreen(owner,ref point);
        var next=(point.X,point.Y,Math.Max(1,width),Math.Max(1,height));
        // LayoutUpdated also fires for the timeline and text; an unchanged
        // HWND rectangle must not notify the video renderer or driver again.
        if(bounds==next)return;
        if(SetWindowPos(Handle,0,next.Item1,next.Item2,next.Item3,next.Item4,0x0014))bounds=next;
    }
    public void Show(bool visible)=>ShowWindow(Handle,visible?(owner!=0?8:5):0);
    internal void Raise()=>SetWindowPos(Handle,0,0,0,0,0,0x0013);
    public void Dispose(){if(Handle==0)return;DestroyWindow(Handle);Handle=0;}
    private static nint RenderOnlyWindowProc(nint window,uint message,nuint wparam,nint lparam)
    {
        if(message==0x0084)return -1; // WM_NCHITTEST: HTTRANSPARENT to XAML.
        if(message==0x0021)return 3;  // WM_MOUSEACTIVATE: MA_NOACTIVATE.
        return DefWindowProc(window,message,wparam,lparam);
    }
    private static ushort RegisterVideoClass()
    {
        var value=new WindowClass{Size=(uint)Marshal.SizeOf<WindowClass>(),Procedure=Marshal.GetFunctionPointerForDelegate(windowProc),
            Instance=GetModuleHandle(null),Background=GetStockObject(4),Name="WinfuseVideoSurface"};
        var atom=RegisterClassEx(ref value);
        if(atom==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return atom;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate nint WindowProc(nint window,uint message,nuint wparam,nint lparam);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct WindowClass
    {public uint Size,Style;public nint Procedure;public int ClassExtra,WindowExtra;public nint Instance,Icon,Cursor,Background;public string? Menu,Name;public nint SmallIcon;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern ushort RegisterClassEx(ref WindowClass cls);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern nint DefWindowProc(nint window,uint message,nuint wparam,nint lparam);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern nint GetModuleHandle(string? name);
    [DllImport("gdi32.dll")]private static extern nint GetStockObject(int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern nint CreateWindowEx(uint ex,string cls,string title,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")]private static extern bool ShowWindow(nint h,int command);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool SetLayeredWindowAttributes(nint h,uint key,byte alpha,uint flags);
    [DllImport("user32.dll")]private static extern bool DestroyWindow(nint h);
    [StructLayout(LayoutKind.Sequential)]private struct Point{public int X,Y;}
    [DllImport("user32.dll")]private static extern bool ClientToScreen(nint h,ref Point point);
}
