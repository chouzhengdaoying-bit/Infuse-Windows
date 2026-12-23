using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task CheckVisualInteractionQaAsync(List<object> report)
    {
        var original=preferences.Choices.GetValueOrDefault("外观");var motion=ControlFeedback.MotionAllowed;
        var work=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        var originalSize=AppWindow.Size;var originalPosition=AppWindow.Position;
        AppWindow.Resize(new(work.Width+200,work.Height+150));QueueWindowWorkAreaFit(true);await Task.Delay(400,lifetime.Token);
        if(AppWindow.Size.Width>work.Width||AppWindow.Size.Height>work.Height)throw new InvalidOperationException("Oversized restored window hides its controls outside the display");
        report.Add(new{scene="window-workarea-fit",workWidth=work.Width,workHeight=work.Height,width=AppWindow.Size.Width,height=AppWindow.Size.Height});
        AppWindow.MoveAndResize(new(originalPosition.X,originalPosition.Y,Math.Min(originalSize.Width,work.Width),Math.Min(originalSize.Height,work.Height)));await Task.Delay(200,lifetime.Token);

        try
        {
            foreach(var appearance in new[]{"浅色","深色"})
            {
                preferences.Choices["外观"]=appearance;ApplyTheme();ControlFeedback.MotionAllowed=true;glassNavigation!.RefreshMaterial(Orange);InvalidateNavigationPages();Navigate("Home",false);
                await Task.Delay(450,lifetime.Token);shell.UpdateLayout();
                var title=GlassDescendants(pageHost).OfType<TextBlock>().First(x=>x.FontSize==36);
                if(title.FontWeight.Weight<600||UiTheme.Dark!=(appearance=="深色"))throw new InvalidOperationException("Appearance or title hierarchy is wrong");
                if(!UiTheme.Dark&&(UiTheme.Page.R!=255||UiTheme.Page.G!=255||UiTheme.Page.B!=255))throw new InvalidOperationException("Light page should be clean white");
                if(UiTheme.Dark&&(UiTheme.Page.R!=0||UiTheme.Page.G!=0||UiTheme.Page.B!=0))throw new InvalidOperationException("Dark content background must be pure black");
                report.Add(new{scene="visual-appearance-hierarchy",appearance,weight=title.FontWeight.Weight,page=new{UiTheme.Page.R,UiTheme.Page.G,UiTheme.Page.B}});
                var card=GlassDescendants(pageHost).OfType<Button>().First(x=>GlassDescendants(x).OfType<FrameworkElement>().Any(child=>child.Name=="PosterArtwork"));
                report.Add(new{scene="global-button-feedback",appearance,control="poster",result=await ControlFeedback.CheckQaAsync(card)});
                var toolbar=GlassDescendants(pageHost).OfType<Button>().First(x=>AutomationProperties.GetName(x)==UiStrings.Get("主页选项"));
                for(var node=Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(toolbar);node!=null;node=Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
                    if(node is Border pill&&pill.Background is PlayerGlassBrush&&pill.Shadow!=null)throw new InvalidOperationException("Toolbar retained the heavy stacked shadow");
                report.Add(new{scene="global-button-feedback",appearance,control="toolbar",result=await ControlFeedback.CheckQaAsync(toolbar)});
                report.Add(new{scene="dock-reference-and-contact-optics",appearance,result=await glassNavigation.CheckReferenceQaAsync(VisibleGlassContourQa)});
                await CheckResumeReadabilityQaAsync(report,appearance);
                var missing=(FlowPanel)RatingRow(new Luma.Core.MediaItem{Id="rating-qa",Title="Rating",Path="rating-fixture.mkv",Ratings=[new("Metacritic",0,100,"https://www.metacritic.com/tv/banshee/season-2/","第 2 季")]});
                var missingRow=(StackPanel)missing.Children.Single();var value=missingRow.Children.OfType<TextBlock>().First();
                if(value.Text!="—"||value.Foreground is not SolidColorBrush unknown||unknown.Color!=UiTheme.Color(Gray))throw new InvalidOperationException("Unavailable rating is shown as a real zero or uses the error colour");
                if(!ToolTipService.GetToolTip(missingRow).ToString()!.Contains(UiStrings.Get("暂无评分")))throw new InvalidOperationException("Missing score tooltip unavailable");
                report.Add(new{scene="missing-rating-availability",appearance,text=value.Text,unknown=true});
                Navigate("Settings",false);await Task.Delay(200,lifetime.Token);
                var setting=GlassDescendants(pageHost).OfType<Button>().First(x=>x.IsEnabled&&x.ActualWidth>40&&x.ActualHeight>20);
                report.Add(new{scene="global-button-feedback",appearance,control="settings",result=await ControlFeedback.CheckQaAsync(setting)});
            }
            Navigate("Home",false);await Task.Delay(600,lifetime.Token);
            var gaps=new List<double>();var clock=Stopwatch.StartNew();var last=clock.Elapsed.TotalMilliseconds;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(16)};
            timer.Tick+=(_,_)=>{var now=clock.Elapsed.TotalMilliseconds;gaps.Add(now-last);last=now;};timer.Start();
            try
            {
                foreach(var destination in new[]{"Files","Settings","Search","Home","Files","Search","Settings","Home"})
                {Navigate(destination,false);await Task.Delay(120,lifetime.Token);}
                hardwareProbeAt=DateTimeOffset.MinValue;QueueDisplayHardwareProbe();await displayHardwareProbe;await Task.Delay(350,lifetime.Token);
            }
            finally{timer.Stop();}
            var ordered=gaps.OrderBy(x=>x).ToArray();var maximum=ordered.LastOrDefault();var p95=ordered.Length>0?ordered[(int)((ordered.Length-1)*.95)]:0;
            report.Add(new{scene="ui-dispatcher-responsiveness",samples=ordered.Length,maximum,p95,over250=ordered.Count(x=>x>250),scope="Root pages and periodic real driver probe; cold native model/network startup is separate"});
            if(ordered.Length<15||maximum>250)throw new InvalidOperationException("UI dispatcher stalled during page/driver exercise: "+maximum);
            var folder=Path.Combine(Path.GetTempPath(),"winfuse-preferences-qa-"+Guid.NewGuid().ToString("N"));var path=Path.Combine(folder,"preferences.json");
            try
            {
                Exception? failure=null;var writer=new UiPreferenceWriter(path,error=>failure=error);var enqueue=Stopwatch.StartNew();
                for(var i=0;i<80;i++)writer.Enqueue(JsonSerializer.Serialize(new{revision=i}));
                var enqueueMs=enqueue.Elapsed.TotalMilliseconds;await writer.FlushAsync();
                using var saved=JsonDocument.Parse(await File.ReadAllTextAsync(path,lifetime.Token));
                if(failure!=null||saved.RootElement.GetProperty("revision").GetInt32()!=79||File.Exists(path+".tmp")||enqueueMs>50)throw new InvalidOperationException("Preference queue lost or blocked a rapid change");
                report.Add(new{scene="async-preference-last-write",requests=80,lastRevision=79,enqueueMs,temporaryFileReleased=true});
            }
            finally{if(File.Exists(path))File.Delete(path);if(File.Exists(path+".tmp"))File.Delete(path+".tmp");if(Directory.Exists(folder))Directory.Delete(folder);}
        }
        finally
        {
            if(original==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=original;
            ApplyTheme();ControlFeedback.MotionAllowed=motion;glassNavigation?.RefreshMaterial(Orange);InvalidateNavigationPages();Navigate("Home",false);
        }
    }
}
