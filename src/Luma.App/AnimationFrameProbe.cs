using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace Luma.App;

// Opt-in rendering cadence, not display scanout or a substitute for PresentMon.
// Never subscribe a scene probe or write this report during normal operation.
internal sealed class AnimationFrameProbe(string phase) : IDisposable
{
    private static readonly object writeGate=new();
    private static readonly bool enabled=File.Exists(Path.Combine(AppContext.BaseDirectory,".frame-qa"));
    private readonly List<double> frames=[];
    private bool disposed;
    private readonly string animationMode=AnimationCadence.Current.ToString();
    internal static AnimationFrameProbe? Start(string phase)=>
        enabled?new(phase):null;
    internal void Frame(object args)
    {
        if(!disposed&&args is RenderingEventArgs rendering)
        {
            var time=rendering.RenderingTime.TotalMilliseconds;
            if(frames.Count==0||time>frames[^1])frames.Add(time);
        }
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        var intervals=frames.Zip(frames.Skip(1),(a,b)=>b-a).ToArray();
        if(intervals.Length==0)return;
        var sorted=intervals.Order().ToArray();var mean=intervals.Average();
        var report=JsonSerializer.Serialize(new{phase,animationMode,frames=frames.Count,meanMilliseconds=mean,
            renderingFps=1000/mean,medianMilliseconds=sorted[sorted.Length/2],
            p95Milliseconds=sorted[(int)((sorted.Length-1)*.95)],maxMilliseconds=sorted[^1],
            over16_7Milliseconds=intervals.Count(x=>x>16.7),
            longFrames=intervals.Select((duration,index)=>new{duration,atMilliseconds=frames[index+1]-frames[0]}).Where(x=>x.duration>16.7).ToArray(),
            scope="WinUI Rendering callback cadence; physical display scanout is not measured"})+Environment.NewLine;
        _=Task.Run(()=>{try{lock(writeGate)File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"frame-qa.jsonl"),report);}catch(IOException){}catch(UnauthorizedAccessException){}});
    }
}
