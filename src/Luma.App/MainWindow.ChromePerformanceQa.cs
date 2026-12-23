using Microsoft.UI.Xaml;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunChromePerformanceQaAsync()
    {
        var report=Path.Combine(AppContext.BaseDirectory,"chrome-performance-qa.json");
        var cycles=new List<object>();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(16)};
        var gaps=new List<double>();var clock=Stopwatch.StartNew();var last=0d;
        var originalVisual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell);var originalOpacity=originalVisual.Opacity;
        timer.Tick+=(_,_)=>{var now=clock.Elapsed.TotalMilliseconds;if(last>0)gaps.Add(now-last);last=now;};
        try
        {
            ClosePlayerMenu(false);await player.PlayAsync();
            var before=await Task.Run(()=>new{dropped=Engine.Read("frame-drop-count"),delayed=Engine.Read("vo-delayed-frame-count"),decoderDrops=Engine.Read("decoder-frame-drop-count")});
            for(var cycle=0;cycle<6;cycle++)
            {
                var nativeOnly=HdrSceneRequested&&cycle%2==1;
                originalVisual.Opacity=nativeOnly?0:originalOpacity;
                playerChrome!.Visibility=Visibility.Collapsed;hdrSceneDirty=true;
                await Task.Delay(650,lifetime.Token);
                var hiddenStart=Engine.Read("frame-drop-count");
                var hiddenClock=Stopwatch.StartNew();
                await Task.Delay(900,lifetime.Token);
                var hiddenEnd=Engine.Read("frame-drop-count");
                var hiddenMs=hiddenClock.Elapsed.TotalMilliseconds;
                gaps.Clear();last=0;hdrPaintSamples=[];timer.Start();
                var reveal=Stopwatch.StartNew();hdrSceneInput=DateTimeOffset.UtcNow;TouchPlayer();var synchronousMs=reveal.Elapsed.TotalMilliseconds;
                await Task.Delay(900,lifetime.Token);timer.Stop();
                var samples=hdrPaintSamples.ToArray();hdrPaintSamples=null;
                var visibleEnd=Engine.Read("frame-drop-count");
                cycles.Add(new{cycle,nativeOnly,xamlOpacity=shell.Opacity,synchronousMs,hiddenStart,hiddenEnd,visibleEnd,hiddenMs,visibleMs=reveal.Elapsed.TotalMilliseconds,uiTimerGaps=Summary(gaps),prepare=Summary(samples.Select(x=>x.PrepareMs)),tree=Summary(samples.Select(x=>x.TreeMs)),commit=Summary(samples.Select(x=>x.CommitMs)),draws=samples.Length,samples});
                await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,inProgress=true,cycles}));
            }
            var after=await Task.Run(()=>new{dropped=Engine.Read("frame-drop-count"),delayed=Engine.Read("vo-delayed-frame-count"),decoderDrops=Engine.Read("decoder-frame-drop-count")});
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,before,after,cycles,scene=HdrSceneState(),scope="UI dispatcher and HDR draw/commit CPU durations while full video enhancement remains active; separate from physical presentation timing"},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,cycles,error=ex.ToString()}));}
        finally{originalVisual.Opacity=originalOpacity;timer.Stop();hdrPaintSamples=null;TouchPlayer();}
        static object Summary(IEnumerable<double> sequence)
        {var values=sequence.OrderBy(x=>x).ToArray();return new{count=values.Length,p50=values.Length>0?values[(values.Length-1)/2]:0,p95=values.Length>0?values[(int)((values.Length-1)*.95)]:0,max=values.LastOrDefault(),over33=values.Count(x=>x>33.34),over100=values.Count(x=>x>100)};}
    }
}
