using Luma.App;
using System.Runtime.InteropServices;
internal static class PlaybackTestWindow
{
    internal sealed class MessageWindow:IDisposable
    {
        private readonly Thread thread;private readonly uint threadId;
        public nint Handle{get;}
        public MessageWindow(bool fullscreen=false)
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            var ready=new TaskCompletionSource<(nint,uint)>(TaskCreationOptions.RunContinuationsAsynchronously);
            thread=new Thread(()=>
            {
                try
                {
                    using var host=new NativeVideoHost(0);if(fullscreen)SetWindowLongPtr(host.Handle,-16,unchecked((nint)0x80000000u));SetWindowText(host.Handle,"Winfuse Playback Test");host.Resize(0,0,fullscreen?GetSystemMetrics(0):1280,fullscreen?GetSystemMetrics(1):720);host.Show(true);SetForegroundWindow(host.Handle);ready.SetResult((host.Handle,GetCurrentThreadId()));
                    while(GetMessage(out var message,0,0,0)>0){TranslateMessage(ref message);DispatchMessage(ref message);}
                }
                catch(Exception ex){ready.TrySetException(ex);}
            });
            thread.SetApartmentState(ApartmentState.STA);thread.Start();(Handle,threadId)=ready.Task.GetAwaiter().GetResult();
        }
        public void Resize(int width,int height)=>SetWindowPos(Handle,0,0,0,width,height,0x14);
        public Luma.Infrastructure.DisplayAdapter MoveToGpu(string adapterName,int width=1280,int height=720)
        {
            var output=Luma.Infrastructure.WindowsDisplayAdapter.FindAll().FirstOrDefault(x=>x.Name==adapterName)??throw new InvalidOperationException("No connected display for the requested GPU");
            Rect? bounds=null;
            MonitorCallback callback=(nint monitor,nint dc,ref Rect rect,nint data)=>
            {
                var info=new MonitorInfoEx{Size=Marshal.SizeOf<MonitorInfoEx>(),Device=""};
                if(GetMonitorInfoEx(monitor,ref info)&&info.Device==output.Display)bounds=info.Monitor;
                return true;
            };
            EnumDisplayMonitors(0,0,callback,0);
            if(bounds is not {} area)throw new InvalidOperationException("GPU output monitor not found");
            var availableWidth=area.Right-area.Left;var availableHeight=area.Bottom-area.Top;
            var w=Math.Min(width,availableWidth);var h=Math.Min(height,availableHeight);
            if(!SetWindowPos(Handle,0,area.Left+(availableWidth-w)/2,area.Top+(availableHeight-h)/2,w,h,0x14))throw new InvalidOperationException("Test window could not move to GPU output");
            var actual=Luma.Infrastructure.WindowsDisplayAdapter.ForWindow(Handle);
            if(actual?.Luid!=output.Luid)throw new InvalidOperationException("Test window is not on the requested GPU's display");
            return actual;
        }
        public (int X,int Y,int Width,int Height) MoveToSecondary()
        {
            MonitorInfo? target=null;
            MonitorCallback callback=(nint monitor,nint dc,ref Rect bounds,nint data)=>
            {
                var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
                if(GetMonitorInfo(monitor,ref info)&&(info.Flags&1)==0)target??=info;
                return true;
            };
            EnumDisplayMonitors(0,0,callback,0);
            if(target is not {} display)throw new InvalidOperationException("Secondary monitor required for this benchmark");
            var area=display.Monitor;
            if(!SetWindowPos(Handle,0,area.Left,area.Top,area.Right-area.Left,area.Bottom-area.Top,0x14))throw new InvalidOperationException("Test window could not move to secondary monitor");
            return (area.Left,area.Top,area.Right-area.Left,area.Bottom-area.Top);
        }
        public void Dispose(){PostThreadMessage(threadId,0x12,0,0);thread.Join(3000);}
        [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public int Size;public Rect Monitor,Work;public uint Flags;}
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct MonitorInfoEx{public int Size;public Rect Monitor,Work;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
        private delegate bool MonitorCallback(nint monitor,nint dc,ref Rect bounds,nint data);
        [DllImport("user32.dll")]private static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorCallback callback,nint data);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW",CharSet=CharSet.Unicode)]private static extern bool GetMonitorInfoEx(nint monitor,ref MonitorInfoEx info);
        [StructLayout(LayoutKind.Sequential)]private struct Message{public nint Window;public uint Id;public nuint WParam;public nint LParam;public uint Time;public int X,Y;public uint Private;}
        [DllImport("user32.dll")]private static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool SetWindowText(nint window,string text);
        [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern nint SetWindowLongPtr(nint window,int index,nint value);
        [DllImport("kernel32.dll")]private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]private static extern int GetMessage(out Message message,nint window,uint min,uint max);
        [DllImport("user32.dll")]private static extern bool TranslateMessage(ref Message message);
        [DllImport("user32.dll")]private static extern nint DispatchMessage(ref Message message);
        [DllImport("user32.dll")]private static extern bool PostThreadMessage(uint thread,uint message,nuint wParam,nint lParam);
        [DllImport("user32.dll")]private static extern bool SetWindowPos(nint window,nint after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")]private static extern int GetSystemMetrics(int index);
    }
}
