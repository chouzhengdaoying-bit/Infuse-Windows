using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Luma.App;

public sealed partial class MainWindow
{
    private bool windowFitQueued,windowFitForced,windowFitAfterFullscreen;
    private RectInt32? windowFitArea;
    private uint windowFitDpi;
    private void QueueWindowWorkAreaFit(bool force=false)
    {
        if(shutdownRunning)return;
        if(AppWindow.Presenter.Kind==AppWindowPresenterKind.FullScreen){windowFitAfterFullscreen=true;return;}
        windowFitForced|=force||windowFitAfterFullscreen;windowFitAfterFullscreen=false;
        if(windowFitQueued)return;windowFitQueued=true;
        // Still leave the native presenter callback stack, but don't put
        // visibility-critical fitting behind a continuously active renderer.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal,()=>
        {
            windowFitQueued=false;var forced=windowFitForced;windowFitForced=false;
            if(shutdownRunning||AppWindow.Presenter is not OverlappedPresenter presenter)return;
            var area=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea;
            var dpi=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            var changed=windowFitArea==null||!windowFitArea.Value.Equals(area)||windowFitDpi!=dpi;
            windowFitArea=area;windowFitDpi=dpi;
            if(!changed&&!forced)return;
            if(changed)
            {
                presenter.PreferredMinimumWidth=Math.Max(1,Math.Min((int)(900*dpi/96d),area.Width-40));
                presenter.PreferredMinimumHeight=Math.Max(1,Math.Min((int)(640*dpi/96d),area.Height-40));
            }
            if(presenter.State!=OverlappedPresenterState.Restored)return;
            var size=AppWindow.Size;var position=AppWindow.Position;
            // Keep intentional window placement and spanning when it fits.
            // A DPI-expanded oversized window must leave every control reachable.
            if(size.Width<=area.Width&&size.Height<=area.Height)return;
            var width=Math.Min(size.Width,area.Width);var height=Math.Min(size.Height,area.Height);
            var x=Math.Clamp(position.X,area.X,area.X+area.Width-width);var y=Math.Clamp(position.Y,area.Y,area.Y+area.Height-height);
            AppWindow.MoveAndResize(new(x,y,width,height));
            StartupTrace.Mark("window-workarea-fitted",new{width,height,x,y,dpi});
        });
    }
}
