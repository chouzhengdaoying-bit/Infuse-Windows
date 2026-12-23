using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace Luma.App;

public sealed partial class MainWindow
{
    private OverlappedPresenter? windowedPresenter;
    private OverlappedPresenterState windowedState;
    private bool updatingWindowChrome;
    private bool windowChromeSyncQueued;
    private long playerWindowRevision;
    private Border? playerWindowButtons;
    private FontIcon? playerMaximizeIcon;
    private Grid? appCaption;
    private FontIcon? appMaximizeIcon;

    private void BuildHdrCaption()
    {
        appCaption=new Grid{Name="HdrWindowCaption",Height=32,VerticalAlignment=VerticalAlignment.Top};
        appCaption.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        appCaption.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var drag=new Grid{Background=UiTheme.Raw("#00000000")};
        drag.Children.Add(new TextBlock{Text="Winfuse",FontSize=12,Margin=new(12,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        drag.PointerPressed+=(_,e)=>
        {
            if(!e.GetCurrentPoint(drag).Properties.IsLeftButtonPressed)return;
            e.Handled=true;
            var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
            ReleaseCapture();SendCaptionMessage(hwnd,0x00A1,2,0); // Native caption drag preserves snapping.
            activePointers.Clear();
        };
        var actions=new StackPanel{Orientation=Orientation.Horizontal};Grid.SetColumn(actions,1);
        Button Caption(string glyph,string name,Action action)
        {
            var icon=new FontIcon{Glyph=glyph,FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=12};
            var button=Button(icon,action,name,"#00000000",0);button.Width=46;button.Height=32;
            actions.Children.Add(button);return button;
        }
        Caption("\uE921","最小化窗口",()=>{if(AppWindow.Presenter is OverlappedPresenter p)p.Minimize();});
        var maximize=Caption("\uE922","最大化或还原窗口",()=>{if(AppWindow.Presenter is OverlappedPresenter p){if(p.State==OverlappedPresenterState.Maximized)p.Restore();else p.Maximize();}});
        appMaximizeIcon=(FontIcon)maximize.Content;
        Caption("\uE8BB","关闭窗口",Close);
        appCaption.Children.Add(drag);appCaption.Children.Add(actions);
        Canvas.SetZIndex(appCaption,1000);shell.Children.Add(appCaption);
    }
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint SendCaptionMessage(nint hwnd,uint message,nint wParam,nint lParam);

    private void ApplyNativeCaptionTheme()
    {
        // AppWindow.TitleBar installs a separate caption/provider tree. Its
        // teardown during SetPresenter currently releases an already retired
        // caption-button provider. Let DWM own captions and accessibility;
        // theme them without creating that additional provider tree.
        var window=WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dark=UiTheme.Dark?1:0;
        DwmSetWindowAttribute(window,20,ref dark,sizeof(int));
        var background=UiTheme.Page;
        var caption=background.R|(background.G<<8)|(background.B<<16);
        var foreground=UiTheme.Color(UiTheme.Dark?"#F2F2F5":"#222226");
        var text=foreground.R|(foreground.G<<8)|(foreground.B<<16);
        DwmSetWindowAttribute(window,35,ref caption,sizeof(int));
        DwmSetWindowAttribute(window,36,ref text,sizeof(int));
        var noBorder=-2; // DWMWA_COLOR_NONE: no SDR-colored outline over the HDR client.
        DwmSetWindowAttribute(window,34,ref noBorder,sizeof(int));
        if(appCaption!=null)
        {
            appCaption.Background=UiTheme.Raw(UiTheme.Dark?"#000000":"#FFFFFF");
            foreach(var label in GlassDescendants(appCaption).OfType<TextBlock>())label.Foreground=UiTheme.Raw(UiTheme.Dark?"#F2F2F5":"#222226");
            foreach(var icon in GlassDescendants(appCaption).OfType<FontIcon>())icon.Foreground=UiTheme.Raw(UiTheme.Dark?"#F2F2F5":"#222226");
        }
    }
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window,uint attribute,ref int value,int size);

    private void QueueWindowChromeSync()
    {
        if(shutdownRunning||windowChromeSyncQueued)return;
        windowChromeSyncQueued=true;
        // Changed can run inside SetPresenter's native window-message stack.
        // Apply follow-up chrome changes after that transition has returned.
        if(!DispatcherQueue.TryEnqueue(()=>
        {
            windowChromeSyncQueued=false;
            if(shutdownRunning)return;
            SyncWindowChrome();ResizeVideo();
            if(libraryReady)RefreshAnimationEnvironment();
        }))windowChromeSyncQueued=false;
    }

    // The driver video HWND is owned and sits above native caption buttons.
    // Put window actions in its XAML overlay without reserving a title strip.
    private void BuildPlayerWindowButtons(Grid stage)
    {
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        Button Caption(string glyph,string name,Action action)
        {
            var icon=new FontIcon{Glyph=glyph,FontFamily=new FontFamily("Segoe Fluent Icons"),FontSize=13};
            var button=Button(icon,action,name,"#00000000",8);button.Width=46;button.Height=32;
            icon.Foreground=UiTheme.Raw("#FFFFFF");actions.Children.Add(button);return button;
        }
        Caption("\uE921","最小化窗口",()=>RunPlayerWindowTransition(()=>{if(AppWindow.Presenter is OverlappedPresenter p)p.Minimize();}));
        var maximize=Caption("\uE922","最大化或还原窗口",()=>RunPlayerWindowTransition(()=>{if(AppWindow.Presenter is OverlappedPresenter p){if(p.State==OverlappedPresenterState.Maximized)p.Restore();else p.Maximize();}}));
        playerMaximizeIcon=(FontIcon)maximize.Content;
        Caption("\uE8BB","关闭窗口",Close);
        playerWindowButtons=new Border{Child=actions,Background=UiTheme.Raw("#00000000"),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Visibility=Visibility.Collapsed};
        stage.Children.Add(playerWindowButtons);UpdatePlayerWindowButtons();
    }

    private void UpdatePlayerWindowButtons()
    {
        if(playerWindowButtons==null)return;
        playerWindowButtons.Visibility=playerOverlay!=null&&AppWindow.Presenter is OverlappedPresenter?Visibility.Visible:Visibility.Collapsed;
        if(playerMaximizeIcon!=null)playerMaximizeIcon.Glyph=AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Maximized}?"\uE923":"\uE922";
    }

    private void SyncWindowChrome()
    {
        UpdatePlayerWindowButtons();
        var showCaption=playerOverlay==null&&AppWindow.Presenter is OverlappedPresenter;
        if(appCaption!=null)appCaption.Visibility=showCaption?Visibility.Visible:Visibility.Collapsed;
        pageHost.Margin=new Thickness(0,showCaption?32:0,0,0);
        if(appMaximizeIcon!=null)appMaximizeIcon.Glyph=AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Maximized}?"\uE923":"\uE922";
        if(updatingWindowChrome || AppWindow.Presenter is not OverlappedPresenter presenter)return;
        var title=false;
        if(presenter.HasBorder && presenter.HasTitleBar==title)return;
        updatingWindowChrome=true;
        try { presenter.SetBorderAndTitleBar(true,title); }
        finally { updatingWindowChrome=false; }
    }

    private void EnterFullscreen()
    {
        if(AppWindow.Presenter.Kind==AppWindowPresenterKind.FullScreen)return;
        if(AppWindow.Presenter is OverlappedPresenter presenter){windowedPresenter=presenter;windowedState=presenter.State;}
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    private void RunPlayerWindowTransition(Action transition)
    {
        if(shutdownRunning||closingPlayer||openingPlayer)return;
        var popup=smoothPopup;var stage=playerOverlay;var revision=++playerWindowRevision;
        var restorePopup=popup!=null&&!playerDialog;
        if(restorePopup)popup!.IsOpen=false;
        try
        {
            transition();SyncWindowChrome();LayoutPlayerChrome();ResizeVideo();
        }
        finally
        {
            if(restorePopup)DispatcherQueue.TryEnqueue(()=>
            {
                if(revision!=playerWindowRevision||!ReferenceEquals(popup,smoothPopup)||!ReferenceEquals(stage,playerOverlay)||stage==null||closingPlayer||shutdownRunning||openingPlayer)return;
                ResizeVideo();popup!.IsOpen=true;pauseButton?.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                if(playbackInfoText!=null&&player.Snapshot.State==Luma.Core.PlaybackState.Playing)RequestDisplayFps();
            });
        }
    }

    private void ToggleFullscreen()=>RunPlayerWindowTransition(()=>
    {
        if(AppWindow.Presenter.Kind==AppWindowPresenterKind.FullScreen)
        {
            if(windowedPresenter!=null)AppWindow.SetPresenter(windowedPresenter);
            else AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if(AppWindow.Presenter is OverlappedPresenter presenter)
            {
                if(windowedState==OverlappedPresenterState.Maximized&&presenter.State!=OverlappedPresenterState.Maximized)presenter.Maximize();
                else if(windowedState!=OverlappedPresenterState.Maximized&&presenter.State!=OverlappedPresenterState.Restored)presenter.Restore();
            }
        }
        else EnterFullscreen();
    });

    private void RestoreMaximizedWindow()
    {
        if(AppWindow.Presenter is OverlappedPresenter presenter)presenter.Restore();
        SyncWindowChrome();
    }
}
