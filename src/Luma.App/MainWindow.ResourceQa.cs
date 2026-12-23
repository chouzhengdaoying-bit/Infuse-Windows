using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunResourceQaAsync()
    {
        var report=new List<object>();var output=Path.Combine(AppContext.BaseDirectory,"resource-qa.json");var clock=Stopwatch.StartNew();
        async Task Stage(string name,int wait)
        {
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"resource-qa-stage.txt"),name);StartupTrace.Mark("resource-qa-stage",new{name});
            await Task.Delay(wait,lifetime.Token);
            using var process=Process.GetCurrentProcess();
            var native=playerOverlay==null?null:await Task.Run(()=>new{vfg=Engine.Read("vf-metadata/winfuse_vfg"),voDrops=Engine.Read("frame-drop-count"),decoderDrops=Engine.Read("decoder-frame-drop-count"),avSync=Engine.Read("avsync"),speed=Engine.Read("speed"),audioCorrection=Engine.Read("audio-speed-correction"),videoCorrection=Engine.Read("video-speed-correction"),timePos=Engine.Read("time-pos"),audioPts=Engine.Read("audio-pts"),audio=Engine.Read("current-ao"),sync=Engine.Read("video-sync"),decoder=Engine.Decoder,vo=Engine.VideoOutput,outputWidth=Engine.Read("osd-dimensions/w"),outputHeight=Engine.Read("osd-dimensions/h"),gamma=Engine.Read("video-out-params/gamma")},lifetime.Token);
            report.Add(new{stage=name,elapsed=clock.Elapsed.TotalSeconds,privateBytes=process.PrivateMemorySize64,workingSet=process.WorkingSet64,handles=process.HandleCount,previewDecoder=thumbnailSession!=null,position=player.Snapshot.Position.TotalSeconds,adapter=Engine.GpuAdapter,native});
        }
        try
        {
            var path=Environment.GetCommandLineArgs().Skip(1).First(File.Exists);
            preferences.Choices["插帧"]=Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_NO_VFG")=="1"?"关闭":"NVIDIA VFG";preferences.Choices["插帧倍数"]="3×";preferences.Choices["插帧质量"]="高";
            preferences.Choices["RTX Video Super Resolution"]="自动";preferences.Choices["RTX Video HDR"]="自动";
            Navigate("Home",false);await Stage("library-idle",3000);
            await OpenLocalFileAsync(path);
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE") is {Length:>0} device)await Engine.SetAsync("audio-device",device);
            await Stage("playback-warm",5000);
            if(Environment.GetEnvironmentVariable("WINFUSE_QA_QUEUE_SWEEP")=="1")
            {
                playerChrome!.Visibility=Visibility.Collapsed;
                var index=0;
                foreach(var depth in new[]{1,2,2,1})
                {
                    await Engine.SetAsync("swapchain-depth",depth.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    await Stage($"queue-{index}-{depth}-begin",1500);await Stage($"queue-{index}-{depth}-end",18000);index++;
                }
            }
            else if(int.TryParse(Environment.GetEnvironmentVariable("WINFUSE_QA_STEADY_SECONDS"),out var seconds)&&seconds is >=10 and <=300)
            {
                playerChrome!.Visibility=Visibility.Collapsed;
                await Stage("steady-begin",0);await Stage("steady-end",seconds*1000);
            }
            WarmSeekPreview(selected!,0);if(thumbnailWarmTask!=null)await thumbnailWarmTask.WaitAsync(TimeSpan.FromSeconds(30));
            await Stage("preview-decoder-held",2500);
            HideSeekPreview();playerChrome!.Visibility=Visibility.Collapsed;await Stage("preview-idle",19000);
            await Stage("after-preview-idle",2500);
            for(var cycle=0;cycle<6;cycle++)
            {
                playerChrome.Visibility=Visibility.Collapsed;await Task.Delay(250,lifetime.Token);
                var frames=new List<double>();var watch=Stopwatch.StartNew();
                void Frame(object? sender,object args)=>frames.Add(watch.Elapsed.TotalMilliseconds);
                CompositionTarget.Rendering+=Frame;
                try
                {
                    var build=Stopwatch.StartNew();TouchPlayer();var dispatch=build.Elapsed.TotalMilliseconds;
                    await Task.Delay(900,lifetime.Token);var intervals=frames.Zip(frames.Skip(1),(a,b)=>b-a).Order().ToArray();
                    report.Add(new{stage="control-reveal",cycle,dispatchMilliseconds=dispatch,firstCallbackMilliseconds=frames.FirstOrDefault(),frames=frames.Count,p95Milliseconds=intervals.Length>0?intervals[(int)((intervals.Length-1)*.95)]:0,maxMilliseconds=intervals.LastOrDefault()});
                }
                finally{CompositionTarget.Rendering-=Frame;}
            }
            await Stage("after-control-reveal",2500);await ClosePlayerAsync();
            await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=true,report,scope="In-process UI callbacks and process memory. GPU residency is sampled independently by Windows process/adapter counters."},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=false,report,error=ex.ToString()}));}
    }
}
