using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.Foundation;

namespace Luma.App;

public sealed partial class MainWindow
{
    private Rect? VisibleGlassContourQa(FrameworkElement host,UIElement space)=>UiTheme.HdrGlassActive
        ?hdrSceneRenderer?.IsRimPrepared(host)==true&&host.IsLoaded?host.TransformToVisual(space).TransformBounds(new Rect(0,0,host.ActualWidth,host.ActualHeight)):null
        :GlassRimBrush.RenderedContour(host,space);
    // Local integration coverage of real material hosts and their actual
    // providers. Pixel-level shader checks live in Luma.GlassTests separately.
    private async Task RunGlassCoverageQaAsync()
    {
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
            var materials=hosts.Select(x=>new{type=x.Host.GetType().Name,x.Host.Name,label=AutomationProperties.GetName(x.Host),width=x.Host.ActualWidth,height=x.Host.ActualHeight,refracted=x.Brush.HasRefraction,state=x.Brush.OpticalState,uniform=UiTheme.HasUniformGlass(x.Host),rimExpected=UiTheme.GlassHasRim(x.Host),rimPainted=UiTheme.HdrGlassActive?hdrSceneRenderer?.IsRimPrepared(x.Host)==true:GlassRimBrush.IsPainted(x.Host),paints=x.Brush.OpticalPaints}).ToArray();
            if(stage.Contains("dialog"))StartupTrace.Mark("dialog-glass-qa",new{found=activeGlassDialogHost!=null,parents=activeGlassDialogHost==null?[]:GlassParentStates(activeGlassDialogHost)});
            if(stage.StartsWith("player"))StartupTrace.Mark("player-glass-qa",new{stage,targets=playerGlassBrushes.Count,bitmap=glassBitmap!=null,panelWidth=videoPanel?.ActualWidth,panelHeight=videoPanel?.ActualHeight});
            report.Add(new{stage,materials,normalMaps=GlassNormalMaps.Describe()});
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,inProgress=true,report},new JsonSerializerOptions{WriteIndented=true}));
            if(hosts.Length<minimum||materials.Any(x=>!x.refracted||x.rimExpected&&!x.rimPainted))errors.Add("Missing real optics at "+stage+": "+JsonSerializer.Serialize(materials));
            foreach(var (_,brush) in hosts)brush.SetPressure(1);
            await Task.Delay(180,lifetime.Token);
            if(hosts.Any(x=>x.Brush.Pressure!=1||!x.Brush.HasRefraction))throw new InvalidOperationException("Held optics collapsed at "+stage);
            foreach(var (_,brush) in hosts){brush.SetPressure(.5f);brush.SetPressure(0);}
        }
        try
        {
            await Task.Delay(1500,lifetime.Token);await Record("home",3);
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
            await Record("player-chrome",4);
            await ShowPlayerDevicesAsync();await Record("player-device-panel-and-rows",3);ClosePlayerMenu();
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
            ShowPlayerNumber("Glass coverage",0,-10,10,"ms",_=>Task.CompletedTask);await Record("advanced-popup",2);ClosePlayerMenu();
            ClosePlayerAdvanced();
            var notice=PlayerNoticeAsync("Glass coverage","Actual video underlay");
            try{await Record("player-notice",5);}finally{dismissPlayerNotice?.Invoke();await notice;}
            await ClosePlayerAsync();Navigate("Home");await Record("returned-home",3);
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=errors.Count==0,errors,report,scope="Loaded production material hosts have real underlays; held optics retained. Pixel, physical display and native input validation are separate."},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("glass-coverage-qa-complete");
        }
        catch(Exception ex)
        {
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));
            StartupTrace.Mark("glass-coverage-qa-failed");
        }
    }
}
