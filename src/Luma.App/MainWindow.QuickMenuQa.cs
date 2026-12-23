using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task CheckQuickMenuQaAsync(List<object> report)
    {
        async Task Invoke(Button button)
        {
            var peer=FrameworkElementAutomationPeer.CreatePeerForElement(button)??new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(260,lifetime.Token);shell.UpdateLayout();
        }
        ClosePlayerMenu();await Task.Delay(220,lifetime.Token);ShowPlayerQuickMenu();await Task.Delay(260,lifetime.Token);
        var root=currentQuickMenu??throw new InvalidOperationException("Quick menu missing");
        await CheckQuickMenuLabelsQaAsync(report);
        root.Choices[2].Focus(FocusState.Programmatic);await Task.Delay(60,lifetime.Token);playerKeyboardAnchor!.Focus(FocusState.Programmatic);await Task.Delay(60,lifetime.Token);RestorePlaybackFocus();await Task.Delay(60,lifetime.Token);
        if(!ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot),root.Choices[2]))throw new InvalidOperationException($"Reactivated quick menu focus={Array.FindIndex(root.Choices,x=>ReferenceEquals(x,FocusManager.GetFocusedElement(shell.XamlRoot)))}, remembered={Array.FindIndex(root.Choices,x=>ReferenceEquals(x,root.LastFocus))}, dialog={playerDialog}, active={windowIsActive}");
        report.Add(new{scene="quick-menu-reactivation-focus",row=2,restored=true});root.Choices[0].Focus(FocusState.Programmatic);

        var bounds=root.Surface.TransformToVisual(playerOverlay).TransformBounds(new(0,0,root.Surface.ActualWidth,root.Surface.ActualHeight));
        foreach(var index in new[]{0,1,2,3})
        {
            var source=root.Choices[index];var sourceBounds=source.TransformToVisual(null).TransformBounds(new(0,0,source.ActualWidth,source.ActualHeight));
            await Invoke(source);
            var child=currentQuickMenu??throw new InvalidOperationException("Child menu missing");
            await CheckQuickMenuLabelsQaAsync(report);
            if(ReferenceEquals(child,root)||quickMenuParents.Count!=1||root.Layer.Visibility!=Visibility.Collapsed||child.Choices.Length==0)
                throw new InvalidOperationException("Quick child did not retain a hidden parent");
            if(child.Choices.Any(x=>x.Name!="QuickMenuChoice"))throw new InvalidOperationException("Leaf item still shows a navigation arrow");
            if(!popupMotionOrigins.TryGetValue(child.Surface,out var origin)||origin.Bounds!=sourceBounds)throw new InvalidOperationException("Quick child lost its source row");
            var state=await Engine.CaptureResumeStateAsync();if(state.State!=PlaybackState.Playing)throw new InvalidOperationException("Quick child paused playback");
            if(FocusManager.GetFocusedElement(shell.XamlRoot) is not Button focused||!child.Choices.Contains(focused))throw new InvalidOperationException("Quick child did not focus its selection");
            BackPlayerMenu();await Task.Delay(230,lifetime.Token);shell.UpdateLayout();
            var returned=root.Surface.TransformToVisual(playerOverlay).TransformBounds(new(0,0,root.Surface.ActualWidth,root.Surface.ActualHeight));
            if(!ReferenceEquals(currentQuickMenu,root)||quickMenuParents.Count!=0||!ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot),source)||returned!=bounds||child.Layer.Parent!=null)
                throw new InvalidOperationException($"Quick return failed: row={index}, parent={ReferenceEquals(currentQuickMenu,root)}, stack={quickMenuParents.Count}, focus={ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot),source)}, before={bounds}, after={returned}, childRetained={child.Layer.Parent!=null}");
            report.Add(new{scene="quick-child-return",index,origin=new{sourceBounds.X,sourceBounds.Y,sourceBounds.Width,sourceBounds.Height},sameParent=true,focusRestored=true,playing=true,leafArrows=false});
        }
        // The actual header control follows the same return path as Escape.
        await Invoke(root.Choices[1]);var speedChild=currentQuickMenu!;
        var header=GlassDescendants(speedChild.Layer).OfType<Button>().First(x=>Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(x)==UiStrings.Get("返回播放选项"));
        await Invoke(header);if(!ReferenceEquals(currentQuickMenu,root))throw new InvalidOperationException("Quick header did not return");
        report.Add(new{scene="quick-header-return",sameParent=true});
        await Invoke(root.Choices[1]);
        var choice=currentQuickMenu!.Choices.First(x=>Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(x)==UiStrings.Get("正常"));
        await Invoke(choice);await Task.Delay(200,lifetime.Token);
        if(playerMenu!=null||currentQuickMenu!=null||quickMenuParents.Count!=0||GlassDescendants(playerOverlay!).OfType<Grid>().Any(x=>x.Name=="PlayerQuickMenu"))
            throw new InvalidOperationException("Selection left a menu or hidden parent");
        var after=await Engine.CaptureResumeStateAsync();if(after.State!=PlaybackState.Playing||Math.Abs(after.Speed-1)>.001)throw new InvalidOperationException("Quick selection changed transport unexpectedly");
        report.Add(new{scene="quick-selection-dismiss",allLayersReleased=true,speed=after.Speed,playing=true});
        for(var cycle=0;cycle<12;cycle++)
        {
            ShowPlayerQuickMenu();shell.UpdateLayout();var frame=currentQuickMenu!;
            var previous=invokedMotionOrigin;invokedMotionOrigin=CaptureMotionOrigin(frame.Choices[1]);
            try{ShowPlayerSpeed();}finally{invokedMotionOrigin=previous;}
            BackPlayerMenu();ClosePlayerMenu();await Task.Delay(25,lifetime.Token);
        }
        await Task.Delay(300,lifetime.Token);
        if(playerMenu!=null||currentQuickMenu!=null||quickMenuParents.Count!=0||popupRetirements.Count!=0||GlassDescendants(playerOverlay!).OfType<Grid>().Any(x=>x.Name=="PlayerQuickMenu"))
            throw new InvalidOperationException("Rapid menus left retired layers");
        report.Add(new{scene="rapid-quick-menu-retirement",cycles=12,remainingLayers=0});
        ShowPlayerList("播放列表");await Task.Delay(260,lifetime.Token);
        for(var cycle=0;cycle<12;cycle++)
        {
            var previous=currentQuickMenu!;await Invoke(previous.Choices[0]);
            if(quickMenuParents.Count!=0||previous.Layer.Parent!=null||originRuns.TryGetValue(currentQuickMenu!.Surface,out _)||
                GlassDescendants(playerOverlay!).OfType<Grid>().Count(x=>x.Name=="PlayerQuickMenu")!=1)
                throw new InvalidOperationException("Playlist/chapter sibling switch added a menu level or transition");
        }
        report.Add(new{scene="quick-playlist-chapters-in-place",switches=12,menuLayers=1,parentLevels=0,transition=false});
        ShowPlayerQuickMenu();await Task.Delay(260,lifetime.Token);
        if(currentQuickMenu?.Title!="")throw new InvalidOperationException("Gear did not replace a different toolbar menu");
        report.Add(new{scene="quick-toolbar-menu-switch",gearReplacedPlaylist=true});ClosePlayerMenu();await Task.Delay(230,lifetime.Token);
    }
    private async Task CheckCompactQuickMenuQaAsync(List<object> report)
    {
        var original=AppWindow.Size;var scale=playerOverlay!.XamlRoot.RasterizationScale;
        try
        {
            foreach(var (width,height) in new[]{(640,480),(360,280)})
            {
                AppWindow.Resize(new((int)Math.Round(width*scale),(int)Math.Round(height*scale)));
                await Task.Delay(350,lifetime.Token);LayoutPlayerChrome();ShowPlayerQuickMenu();await Task.Delay(260,lifetime.Token);shell.UpdateLayout();
                var frame=currentQuickMenu!;
                await CheckQuickMenuLabelsQaAsync(report);
                var area=frame.Surface.TransformToVisual(playerOverlay).TransformBounds(new(0,0,frame.Surface.ActualWidth,frame.Surface.ActualHeight));
                if(area.X<0||area.Y<0||area.Right>playerOverlay.ActualWidth+.5||area.Bottom>playerOverlay.ActualHeight+.5||area.Height<45)
                    throw new InvalidOperationException("Compact menu is clipped: "+area);
                report.Add(new{scene="compact-quick-menu-bounds",requestedWidth=width,requestedHeight=height,stageWidth=playerOverlay.ActualWidth,stageHeight=playerOverlay.ActualHeight,menu=new{area.X,area.Y,area.Width,area.Height}});
                ClosePlayerMenu();await Task.Delay(230,lifetime.Token);
            }
        }
        finally{ClosePlayerMenu();AppWindow.Resize(original);await Task.Delay(350,lifetime.Token);}
    }
    private Task CheckQuickMenuLabelsQaAsync(List<object> report)
    {
        var frame=currentQuickMenu??throw new InvalidOperationException("Quick menu missing");
        using var renderer=new HdrUiTreeRenderer(UiCanvasDevice.Current,(float)displayColor.ReferenceWhiteNits);
        foreach(var label in GlassDescendants(frame.Layer).OfType<TextBlock>().Where(x=>x.Name=="QuickMenuLabel"))
        {
            if(label.TextTrimming!=TextTrimming.None||label.MaxLines!=0||label.TextWrapping!=TextWrapping.Wrap)
                throw new InvalidOperationException("Quick menu still limits a label: "+label.Text);
            using var target=new Microsoft.Graphics.Canvas.CanvasRenderTarget(UiCanvasDevice.Current,(float)Math.Ceiling(label.ActualWidth+4),(float)Math.Ceiling(label.ActualHeight+4),96,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,Microsoft.Graphics.Canvas.CanvasAlphaMode.Premultiplied);
            renderer.Render(target,label);

        }
        var layouts=System.Text.Json.JsonSerializer.SerializeToElement(renderer.TextLayoutState);
        foreach(var layout in layouts.EnumerateArray())
            if(layout.GetProperty("layout").GetProperty("Height").GetDouble()>layout.GetProperty("Height").GetDouble()+.5)
                throw new InvalidOperationException("HDR text reflow is clipped: "+layout.GetRawText()+" native="+System.Text.Json.JsonSerializer.Serialize(GlassDescendants(frame.Layer).OfType<TextBlock>().Where(x=>x.Name=="QuickMenuLabel"&&x.Text==layout.GetProperty("Text").GetString()).Select(x=>new{x.MinHeight,x.ActualWidth,x.ActualHeight})));
        report.Add(new{scene="quick-menu-complete-labels",title=frame.Title,layouts});
        return Task.CompletedTask;
    }
}
