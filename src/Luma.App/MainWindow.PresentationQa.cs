using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;

namespace Luma.App;

public sealed partial class MainWindow
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadExclusiveState(nint chain,out int exclusive,out nint output);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]
    private static extern nint ReadPresentationWindowStyle(nint window,int index);

    private async Task CheckPlaybackPresentationQaAsync(List<object> report)
    {
        if(!StartupTrace.LocalQa)throw new InvalidOperationException("Local diagnostics only");
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        var style=ReadPresentationWindowStyle(hwnd,-16).ToInt64();
        var chain=Engine.SwapChain;bool? exclusive=null;
        if(chain!=0)
        {
            var method=Marshal.GetDelegateForFunctionPointer<ReadExclusiveState>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(chain),11*IntPtr.Size));
            Marshal.ThrowExceptionForHR(method(chain,out var state,out var output));
            try{exclusive=state!=0;}finally{if(output!=0)Marshal.Release(output);}
        }
        var outputArea=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).OuterBounds;
        if(AppWindow.Presenter.Kind!=AppWindowPresenterKind.FullScreen||(style&0x00C40000)!=0||exclusive==true||Engine.Read("d3d11-exclusive-fs")!="no"||Engine.Read("fullscreen")!="no")
            throw new InvalidOperationException($"Unexpected fullscreen ownership: style={style:x}, exclusive={exclusive}, presenter={AppWindow.Presenter.Kind}");
        if(Math.Abs(AppWindow.Size.Width-outputArea.Width)>2||Math.Abs(AppWindow.Size.Height-outputArea.Height)>2)
            throw new InvalidOperationException("Borderless window does not cover its display");
        if(Engine.Read("osd-level")!="0"||Engine.Read("osd-bar")!="no"||Engine.Read("osc")!="no")throw new InvalidOperationException("A second native player control layer was enabled");
        var uiText=string.Join("\n",GlassDescendants(playerOverlay!).OfType<TextBlock>().Select(x=>x.Text));
        if(System.Text.RegularExpressions.Regex.IsMatch(uiText,@"\b(?:GPU|CPU)\s+\d+\s*MHz|\bLAT\s+N/A",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidOperationException("External monitor text appeared in the player control tree");
        var externalModules=System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
            .Select(x=>x.ModuleName).Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x,"nvspcap|nvcamera|rtsshooks|gameoverlay",System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToArray();
        report.Add(new{scene="borderless-presentation-ownership",presenter=AppWindow.Presenter.Kind.ToString(),style=$"{style:x}",exclusive,exclusiveOption=Engine.Read("d3d11-exclusive-fs"),nativeControls=false,externalModules,
            scope="Own XAML text tree, mpv OSD options and actual DXGI fullscreen state; does not certify external driver overlay behaviour"});

        ToggleFullscreen();await Task.Delay(400,lifetime.Token);
        var original=AppWindow.Presenter as OverlappedPresenter??throw new InvalidOperationException("Expected windowed presenter");
        var originalState=original.State;var originalPosition=AppWindow.Position;var originalSize=AppWindow.Size;
        var states=new List<object>();
        foreach(var maximize in new[]{false,true})
        {
            RunPlayerWindowTransition(()=>{if(maximize)original.Maximize();else original.Restore();});
            await Task.Delay(350,lifetime.Token);
            var before=original.State;var size=AppWindow.Size;
            ToggleFullscreen();await Task.Delay(350,lifetime.Token);ToggleFullscreen();await Task.Delay(400,lifetime.Token);
            if(AppWindow.Presenter is not OverlappedPresenter returned||returned.State!=before||!AppWindow.Size.Equals(size))throw new InvalidOperationException("Fullscreen return lost window size/state");
            states.Add(new{before=before.ToString(),after=returned.State.ToString(),size.Width,size.Height});
        }
        RunPlayerWindowTransition(()=>{if(originalState==OverlappedPresenterState.Maximized)original.Maximize();else{original.Restore();AppWindow.MoveAndResize(new(originalPosition.X,originalPosition.Y,originalSize.Width,originalSize.Height));}});
        await Task.Delay(350,lifetime.Token);ToggleFullscreen();await Task.Delay(400,lifetime.Token);
        report.Add(new{scene="fullscreen-window-state-return",states,restored=true});
    }
}
