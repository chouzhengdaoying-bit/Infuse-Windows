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
        long hiddenDrops=0,visibleDrops=0;
        var errors=new List<string>();
        var expectScene=hdrSceneRequested;
        static long Drops(string? value)=>long.TryParse(value,out var count)&&count>=0?count:throw new InvalidDataException("Invalid VO drop counter");
        var originalVisual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell);var originalOpacity=originalVisual.Opacity;
        timer.Tick+=(_,_)=>{var now=clock.Elapsed.TotalMilliseconds;if(last>0)gaps.Add(now-last);last=now;};
        try
        {
            ClosePlayerMenu(false);await player.PlayAsync();
            var before=await Task.Run(()=>new{dropped=Engine.Read("frame-drop-count"),delayed=Engine.Read("vo-delayed-frame-count"),decoderDrops=Engine.Read("decoder-frame-drop-count")});
            for(var cycle=0;cycle<6;cycle++)
            {
                var hideQpc=Stopwatch.GetTimestamp();
                var nativeOnly=HdrSceneRequested&&cycle%2==1;
                originalVisual.Opacity=nativeOnly?0:originalOpacity;
                playerChrome!.Visibility=Visibility.Collapsed;hdrSceneDirty=true;
                await Task.Delay(650,lifetime.Token);
                var hiddenQpc=Stopwatch.GetTimestamp();
                var hiddenStart=Engine.Read("frame-drop-count");
                var hiddenClock=Stopwatch.StartNew();
                await Task.Delay(900,lifetime.Token);
                var hiddenEnd=Engine.Read("frame-drop-count");
                var hiddenMs=hiddenClock.Elapsed.TotalMilliseconds;
                gaps.Clear();last=0;hdrPaintSamples=[];timer.Start();
                var revealQpc=Stopwatch.GetTimestamp();
                var reveal=Stopwatch.StartNew();TouchPlayer();var synchronousMs=reveal.Elapsed.TotalMilliseconds;
                await Task.Delay(900,lifetime.Token);timer.Stop();
                var endQpc=Stopwatch.GetTimestamp();
                var samples=hdrPaintSamples.ToArray();hdrPaintSamples=null;
                var visibleEnd=Engine.Read("frame-drop-count");
                var hidden=Drops(hiddenEnd)-Drops(hiddenStart);var visible=Drops(visibleEnd)-Drops(hiddenEnd);
                if(hidden<0||visible<0)errors.Add($"Cycle {cycle}: VO counter reset");
                hiddenDrops+=hidden;visibleDrops+=visible;
                if(gaps.Count==0||synchronousMs>100||gaps.Max()>100)errors.Add($"Cycle {cycle}: UI dispatcher stall");
                if(playerChrome.Visibility!=Visibility.Visible||expectScene&&
                    (!HdrSceneRequested||hdrSceneVideo==0||!samples.Any(sample=>sample.Primitives>0)))
                    errors.Add($"Cycle {cycle}: control layer missing");
                cycles.Add(new{cycle,hideQpc,hiddenQpc,revealQpc,endQpc,qpcHz=Stopwatch.Frequency,nativeOnly,xamlOpacity=shell.Opacity,synchronousMs,hiddenStart,hiddenEnd,visibleEnd,hiddenMs,visibleMs=reveal.Elapsed.TotalMilliseconds,uiTimerGaps=Summary(gaps),prepare=Summary(samples.Select(x=>x.PrepareMs)),tree=Summary(samples.Select(x=>x.TreeMs)),commit=Summary(samples.Select(x=>x.CommitMs)),draws=samples.Length,samples});
                await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,inProgress=true,cycles}));
            }
            var after=await Task.Run(()=>new{dropped=Engine.Read("frame-drop-count"),delayed=Engine.Read("vo-delayed-frame-count"),decoderDrops=Engine.Read("decoder-frame-drop-count")});
            if(visibleDrops>hiddenDrops+1)errors.Add("More than one additional VO drop during reveals");
            if(Drops(after.dropped)-Drops(before.dropped)>Math.Max(1,Engine.ObservedDiagnostics.SourceFps*clock.Elapsed.TotalSeconds*.005*
                (Engine.MotionInterpolationActive&&int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_FACTOR"),out var multiplier)?multiplier:1)))
                errors.Add("More than 0.5% of expected video frames lost");
            if(Drops(after.decoderDrops)!=Drops(before.decoderDrops))errors.Add("Decoder drop count changed");
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=errors.Count==0,errors,hiddenDrops,visibleDrops,before,after,cycles,scene=HdrSceneState(),scope="UI dispatcher and HDR draw/commit CPU durations while full video enhancement remains active; separate from physical presentation timing"},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,cycles,error=ex.ToString()}));}
        finally{originalVisual.Opacity=originalOpacity;timer.Stop();hdrPaintSamples=null;TouchPlayer();}
        static object Summary(IEnumerable<double> sequence)
        {var values=sequence.OrderBy(x=>x).ToArray();return new{count=values.Length,p50=values.Length>0?values[(values.Length-1)/2]:0,p95=values.Length>0?values[(int)((values.Length-1)*.95)]:0,max=values.LastOrDefault(),over33=values.Count(x=>x>33.34),over100=values.Count(x=>x>100)};}
    }
}
