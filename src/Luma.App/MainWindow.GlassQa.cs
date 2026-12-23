using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.Foundation;

namespace Luma.App;

public sealed partial class MainWindow
{
    private Rect? VisibleGlassContourQa(FrameworkElement host,FrameworkElement space,bool rim)
    {
        if(UiTheme.HdrGlassActive)return hdrSceneRenderer?.DrawnContourQa(host,space,rim);
        return rim?GlassRimBrush.RenderedContour(host,space):
            host.TransformToVisual(space).TransformBounds(new Rect(0,0,host.ActualWidth,host.ActualHeight));
    }
    // Local integration coverage of real material hosts and their actual
    // providers, including a synthetic pixel test inside the active D3D11 renderer.
    private async Task RunGlassCoverageQaAsync()
    {
        var savedAppearance=preferences.Choices.GetValueOrDefault("外观");
        var theme=Environment.GetEnvironmentVariable("WINFUSE_QA_GLASS_THEME");
        var report=new List<object>();var errors=new List<string>();var path=Path.Combine(AppContext.BaseDirectory,"glass-coverage-qa.json");
        bool Visible(FrameworkElement host)
        {
            if(!UiTheme.IsGlassHostLoaded(host)||host.ActualWidth<1||host.ActualHeight<1)return false;
            for(DependencyObject? parent=host;parent!=null;parent=VisualTreeHelper.GetParent(parent))
                if(parent is UIElement element&&(element.Visibility!=Visibility.Visible||element.Opacity<.01))return false;
            return true;
        }
        async Task Record(string stage,int minimum)
        {
            await Task.Delay(600,lifetime.Token);
            var hosts=UiTheme.LoadedGlassHosts.Where(x=>Visible(x.Host)).ToArray();
            for(var attempt=0;attempt<30&&hosts.Any(x=>!x.Brush.HasRefraction);attempt++)
            {await Task.Delay(100,lifetime.Token);hosts=UiTheme.LoadedGlassHosts.Where(x=>Visible(x.Host)).ToArray();}
            var materials=hosts.Select(x=>new{type=x.Host.GetType().Name,x.Host.Name,label=AutomationProperties.GetName(x.Host),width=x.Host.ActualWidth,height=x.Host.ActualHeight,renderedOpacity=hdrSceneRenderer?.DrawnOpacityQa(x.Host),refracted=x.Brush.HasRefraction,state=x.Brush.OpticalState,uniform=UiTheme.HasUniformGlass(x.Host),rimExpected=UiTheme.GlassHasRim(x.Host),rimPainted=UiTheme.HdrGlassActive?hdrSceneRenderer?.IsRimPrepared(x.Host)==true:GlassRimBrush.IsPainted(x.Host),paints=x.Brush.OpticalPaints}).ToArray();
            if(stage.Contains("dialog"))StartupTrace.Mark("dialog-glass-qa",new{found=activeGlassDialogHost!=null,parents=activeGlassDialogHost==null?[]:GlassParentStates(activeGlassDialogHost)});
            if(stage.StartsWith("player"))StartupTrace.Mark("player-glass-qa",new{stage,targets=playerGlassBrushes.Count,bitmap=glassBitmap!=null,panelWidth=videoPanel?.ActualWidth,panelHeight=videoPanel?.ActualHeight});
            report.Add(new{stage,materials,dark=UiTheme.Dark,probe=playerOverlay!=null&&DirectVideoGlass?Engine.CheckGpuGlass():(int?)null,normalMaps=GlassNormalMaps.Describe()});
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,inProgress=true,report},new JsonSerializerOptions{WriteIndented=true}));
            if(hosts.Length<minimum||materials.Any(x=>!x.refracted||x.rimExpected&&!x.rimPainted))errors.Add("Missing real optics at "+stage+": "+JsonSerializer.Serialize(materials));
            if((stage is "player-notice" or "player-modal"||stage.StartsWith("advanced-")||stage is "player-quick-menu" or "player-quick-speed" or "player-device-panel-and-rows")
                &&UiTheme.HdrGlassActive&&hosts.Any(x=>x.Brush.IsPanel&&hdrSceneRenderer?.DrawnOpacityQa(x.Host) is not >=.999f))
                errors.Add("A settled popup remained faded at "+stage);
            foreach(var (_,brush) in hosts)brush.SetPressure(1);
            await Task.Delay(180,lifetime.Token);
            if(hosts.Any(x=>x.Brush.Pressure!=1||!x.Brush.HasRefraction))throw new InvalidOperationException("Held optics collapsed at "+stage);
            foreach(var (_,brush) in hosts){brush.SetPressure(.5f);brush.SetPressure(0);}
        }
        try
        {
            await SelectQaDisplayAsync();
            if(theme is "light" or "dark")
            {
                preferences.Choices["外观"]=theme=="dark"?"深色":"浅色";
                ApplyTheme();glassNavigation?.RefreshMaterial(Orange);InvalidateNavigationPages();Navigate("Home",false);
            }
            await Task.Delay(1500,lifetime.Token);await Record("home",3);
            Navigate("Files");await Record("files",2);
            var cards=GlassDescendants(pageHost).OfType<Grid>().Where(x=>x.Tag as string=="FileSourceCard").ToArray();
            if(cards.Any(x=>x.Background is not SolidColorBrush b||b.Color!=UiTheme.Color(UiTheme.Dark?"#222325":"#FFFFFF")||
                x.CornerRadius.TopLeft<20||!GlassDescendants(x).OfType<Microsoft.UI.Xaml.Shapes.Path>()
                    .Any(icon=>icon.Stroke is SolidColorBrush stroke&&stroke.Color==UiTheme.Color(Orange)&&icon.StrokeThickness>=1.5)))
                errors.Add("Source card missed its themed background, rounded corners or accent star");
            Navigate("Search");await Record("search",3);
            searchScroll?.ChangeView(null,300,null,true);await Record("search-scrolled",3);
            Navigate("Settings");await Record("settings-avatar",3);
            Navigate("Home");await Record("cached-home",3);
            ShowHomeEditor();await Record("home-editor",4);
            if(!UiTheme.LoadedGlassHosts.Any(x=>x.Host.Name=="HomeEditorGlass"&&x.Brush.HasRefraction))throw new InvalidOperationException("Home editor has no real backdrop optics");
            var editorButtons=GlassDescendants(overlay!).OfType<Button>().Select(AutomationProperties.GetName).ToArray();
            if(UiStrings.English&&editorButtons.Any(x=>x.StartsWith("添加 ")||x.StartsWith("移除 ")||x.StartsWith("重命名 ")))throw new InvalidOperationException("Home editor action names were not localized");
            var libraryAction=preferences.HomeSections.Contains("Library")?UiStrings.Format($"移除 {SectionTitle("Library")}"):UiStrings.Format($"添加 {SectionTitle("Library")}");
            if(!editorButtons.Contains(libraryAction))throw new InvalidOperationException("Home editor mislabeled the Library section");
            CloseOverlay();Notify("Glass coverage");await Record("home-notification",4);
            if(!UiTheme.LoadedGlassHosts.Any(x=>x.Host.Name=="NotificationGlass"&&x.Brush.HasRefraction))throw new InvalidOperationException("Notification has no real backdrop optics");
            DismissToast();
            var item=items.FirstOrDefault(x=>x.HasMetadata)??items.FirstOrDefault()??throw new InvalidOperationException("A library item is required");
            OpenDetail(item);await sceneSlide;await Record("detail",4);
            var headerIcons=GlassDescendants(detailHeader!).OfType<Microsoft.UI.Xaml.Shapes.Path>().ToArray();
            if(headerIcons.Length<2||headerIcons.Any(x=>x.Stroke is not SolidColorBrush b||b.Color!=UiTheme.Color(UiTheme.Foreground(Ink))))
                errors.Add("Detail header icons must use the active foreground");
            ShowMenu([("gear","光学检查",()=>{})]);await Record("detail-menu",5);CloseOverlay();
            var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,Title="Glass coverage",Content="Actual page underlay",CloseButtonText="Close"};
            var shown=ShowGlassDialogAsync(dialog);
            try{await Record("detail-dialog",9);}finally{HideGlassDialog(dialog);await shown;}
            for(var repeat=0;repeat<2;repeat++)
            {
                var reopened=new ContentDialog{Title="Glass reopen",Content=new TextBlock{Text="Template lifetime"},CloseButtonText="Cancel",XamlRoot=shell.XamlRoot};
                var reopenedTask=ShowGlassDialogAsync(reopened);
                try{await Record("detail-dialog-reopen-"+repeat,9);}finally{HideGlassDialog(reopened);await reopenedTask;}
            }
            var fixture=Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists)??throw new InvalidOperationException("A local playback fixture is required");
            await OpenLocalFileAsync(fixture);await Task.Delay(1000,lifetime.Token);await player.PauseAsync();TouchPlayer();if(!DirectVideoGlass)await UpdateGlassFrameAsync();
            if(DirectVideoGlass)
            {
                Engine.CheckGpuGlass(request:true);
                await Engine.RedrawPausedGlassAsync();
                for(int i=0;i<60&&Engine.CheckGpuGlass()==-1;i++)await Task.Delay(50,lifetime.Token);
                if(Engine.CheckGpuGlass()!=1)
                    throw new InvalidOperationException("D3D11 glass pixel validation failed on the active output: "+Engine.CheckGpuGlass());
            }
            await Record("player-chrome",4);
            var previousPasses=Engine.GpuGlassDiagnostics?.Passes;
            ShowPlayerQuickMenu();await Record("player-quick-menu",5);
            if(DirectVideoGlass&&Engine.GpuGlassDiagnostics?.Passes<=previousPasses)
                errors.Add("Opening the paused menu did not present its backdrop");
            var quickRoot=currentQuickMenu??throw new InvalidOperationException("Quick menu did not open");
            var quickLabels=GlassDescendants(quickRoot.Surface).OfType<TextBlock>().Where(x=>x.Name=="QuickMenuLabel").ToArray();
            if(quickLabels.Length!=5||quickLabels.Any(x=>x.Foreground is not SolidColorBrush ink||ink.Color!=PlayerPalette.Ink.Color||
                x.IsTextTrimmed||x.TextTrimming!=TextTrimming.None))
                errors.Add("Quick menu labels did not follow the selected theme or wrapped incorrectly");
            var marks=GlassDescendants(quickRoot.Surface).OfType<Border>().Where(x=>x.Name=="QuickMenuFocusMark").ToArray();
            if(marks.Length==0||marks.Any(x=>!ReferenceEquals(x.Background,PlayerPalette.Accent)))
                errors.Add("Quick menu focus indicators are not theme aware");
            var originalTheme=preferences.Choices.GetValueOrDefault("外观");
            var originalDark=UiTheme.Dark;
            var colors=new[]{PlayerPalette.Ink,PlayerPalette.Secondary,PlayerPalette.Symbol,PlayerPalette.Separator,
                PlayerPalette.Track,PlayerPalette.SwitchOff,PlayerPalette.Warning,PlayerPalette.Accent};
            var originals=colors.Select(x=>x.Color).ToArray();
            var videoInk=PlayerPalette.Video.Color;
            var videoHint=PlayerPalette.VideoDim.Color;
            try
            {
                preferences.Choices["外观"]=originalDark?"浅色":"深色";ApplyTheme();
                await Task.Delay(320,lifetime.Token);if(DirectVideoGlass)UpdateDirectVideoGlass();
                var backdrop=GlassDescendants(quickRoot.Surface).OfType<Border>()
                    .Select(x=>x.Background).OfType<PlayerGlassBrush>().Single(x=>x.IsPanel);
                var fill=backdrop.HdrState.Tint;
                if(UiTheme.Dark==originalDark||colors.Where((brush,i)=>brush.Color==originals[i]).Any()||
                    PlayerPalette.Video.Color!=videoInk||PlayerPalette.VideoDim.Color!=videoHint||
                    (fill.R<100)!=UiTheme.Dark||
                    quickLabels.Any(x=>x.Foreground is not SolidColorBrush color||color.Color!=PlayerPalette.Ink.Color)||
                    !ReferenceEquals(quickRoot,currentQuickMenu)||
                    DirectVideoGlass&&!directGlassRegions.Any(x=>Math.Abs(x.Readability)>=.75f&&(x.Readability>0)==UiTheme.Dark))
                    errors.Add("Live theme change did not update the current menu");
            }
            finally
            {
                if(originalTheme==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=originalTheme;
                ApplyTheme();await Task.Delay(140,lifetime.Token);
            }
            if(UiTheme.Dark!=originalDark||colors.Where((brush,i)=>brush.Color!=originals[i]).Any()||
                PlayerPalette.Video.Color!=videoInk||PlayerPalette.VideoDim.Color!=videoHint)
                errors.Add("Player control colors did not return to the original theme");
            var previousOrigin=invokedMotionOrigin;
            invokedMotionOrigin=CaptureMotionOrigin(quickRoot.Choices[1]);
            try{ShowPlayerSpeed();}finally{invokedMotionOrigin=previousOrigin;}
            await Record("player-quick-speed",5);
            if(quickRoot.Layer.Visibility!=Visibility.Collapsed||quickMenuParents.Count!=1)
                errors.Add("A nested menu must hide its parent glass");
            BackPlayerMenu();await Task.Delay(250,lifetime.Token);ClosePlayerMenu();await Task.Delay(250,lifetime.Token);
            TouchPlayer();
            await ShowPlayerDevicesAsync();await Record("player-device-panel-and-rows",1);
            var deviceRows=GlassDescendants(playerDevicePanel!).OfType<Button>().Where(x=>x.Name=="PlayerDeviceChoice").ToArray();
            if(deviceRows.Length<2||deviceRows.Any(x=>x.Background is PlayerGlassBrush||x.BorderThickness!=new Thickness(0)))
                errors.Add("Device options must remain frameless within the single panel");
            if(deviceRows.SelectMany(GlassDescendants).OfType<TextBlock>().Any(x=>x.TextTrimming!=TextTrimming.None||x.IsTextTrimmed))
                errors.Add("Device names must wrap without truncation");
            ClosePlayerMenu();
            await ShowPlaybackInfoAsync();await Record("player-playback-info",4);ClosePlaybackInfo();
            // Text diagnostics must not add a video material or capture work.
            await player.PlayAsync();playerChrome!.Visibility=Visibility.Collapsed;
            await Task.Delay(300,lifetime.Token);var infoCaptures=glassFrameSamples;await ShowPlaybackInfoAsync();await Task.Delay(2200,lifetime.Token);
            await Record("player-playback-info-playing-alone",0);
            if(glassFrameSamples!=infoCaptures||playbackInfo?.Background!=null||playbackInfoText?.Text.Length<20||DirectVideoGlass&&Engine.GpuGlassDiagnostics?.Count!=0)throw new InvalidOperationException("Text information overlay added a material or capture work");
            ClosePlaybackInfo();
            Notify("Glass coverage");playerChrome.Visibility=Visibility.Collapsed;var toastRevision=glassPaintRevision;var toastPasses=Engine.GpuGlassDiagnostics?.Passes??0;var toastCaptures=glassFrameSamples;await Task.Delay(2200,lifetime.Token);
            await Record("player-notification-playing-alone",1);
            if(DirectVideoGlass?glassFrameSamples!=toastCaptures||(Engine.GpuGlassDiagnostics?.Passes??0)<toastPasses+45:glassPaintRevision<toastRevision+2)throw new InvalidOperationException("Notification did not update its live video glass");
            DismissToast();await player.PauseAsync();TouchPlayer();
            foreach(var tab in new[]{"视频","音频","字幕","画面增强","NVIDIA","AMD"})
            {
                // The settings sheet now owns one outer material. The old
                // second host was the nested tab capsule the user removed.
                ShowPlayerAdvanced(tab);await Record("advanced-"+tab,1);
            }
            ShowPlayerNumber("Glass coverage",0,-75,75,"ms",_=>Task.CompletedTask);
            await Record("advanced-popup",2);
            var number=GlassDescendants(playerMenu!).OfType<NumberBox>().Single();
            foreach(var (increase,expected) in new[]{(true,50),(true,75),(true,75),(false,25),(false,-25),(false,-75),(false,-75)})
            {
                var id=increase?"PlayerNumberIncrease":"PlayerNumberDecrease";
                var button=GlassDescendants(playerMenu!).OfType<Button>().Single(x=>x.Name==id);
                var peer=FrameworkElementAutomationPeer.CreatePeerForElement(button)??new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                await Task.Delay(100,lifetime.Token);
                if(number.Value!=expected||button.ActualWidth<40||button.ActualHeight<40)
                    errors.Add($"Delay step {id} expected {expected}, got {number.Value}");
            }
            ClosePlayerMenu();
            ClosePlayerAdvanced();
            var notice=PlayerNoticeAsync("Glass coverage","Actual video underlay");
            try
            {
                await Record("player-notice",1);
                if(playerChrome?.Visibility==Visibility.Visible)errors.Add("Transport visible behind the player notice");
            }
            finally{dismissPlayerNotice?.Invoke();await notice;}
            var playbackDialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,
                Title="Playback settings",Content="Check the modal surface",CloseButtonText="Close"};
            var visibleDialog=ShowGlassDialogAsync(playbackDialog);
            try
            {
                await Record("player-modal",1);
                if(HdrSceneRequested)
                {
                    var backdrop=playerOverlay!.Children.OfType<Grid>().Single(x=>x.Name=="HdrDialogHost");
                    if(backdrop.Background is not SolidColorBrush brush||brush.Color.A!=0||playerChrome?.Visibility==Visibility.Visible)
                        errors.Add("Playback dialog changed the movie outside its glass or left transport visible");
                }
                else if(playbackDialog.Resources["ContentDialogSmokeFill"] is not SolidColorBrush smoke||smoke.Color.A!=0)
                    errors.Add("The XAML playback dialog dims the movie");
            }
            finally{HideGlassDialog(playbackDialog);await visibleDialog;}
            // Keep the opposite theme through dismissal. Pages hidden under
            // the movie must not come back with brushes from the old theme.
            try
            {
                preferences.Choices["外观"]=originalDark?"浅色":"深色";
                InvalidateNavigationPages();ApplyTheme();glassNavigation?.RefreshMaterial(Orange);RefreshAppearance();
                await ClosePlayerAsync();await sceneSlide;
                if(cachedDetailPage==null||detailAppearance!=(UiTheme.Dark,Orange)||
                    cachedDetailPage.Background is not SolidColorBrush page||page.Color!=UiTheme.Page||
                    GlassDescendants(detailHeader!).OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(icon=>
                        icon.Stroke is not SolidColorBrush ink||ink.Color!=UiTheme.Color(UiTheme.Foreground(Ink))))
                    errors.Add("Returning to details reused an obsolete appearance");
            }
            finally
            {
                if(originalTheme==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=originalTheme;
                InvalidateNavigationPages();ApplyTheme();glassNavigation?.RefreshMaterial(Orange);RefreshAppearance();
            }
            Navigate("Home");await Record("returned-home",3);
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=errors.Count==0,errors,report,scope="Loaded hosts, held optics, live themes and synthetic D3D11 pixels on the active renderer. Physical display validation remains separate."},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("glass-coverage-qa-complete");
        }
        catch(Exception ex)
        {
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("glass-coverage-qa-failed");
        }
        finally
        {
            if(theme is "light" or "dark")
            {
                if(savedAppearance==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=savedAppearance;
                ApplyTheme();glassNavigation?.RefreshMaterial(Orange);InvalidateNavigationPages();
                if(playerOverlay==null&&!shutdownRunning)Navigate("Home",false);
            }
        }
    }
}
