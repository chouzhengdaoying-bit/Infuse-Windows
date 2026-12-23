using System.Globalization;
using System.Text.Json;

namespace Luma.App;

// QA only. Count frames delivered to the VO separately from actual scanout,
// which requires the external PresentMon capture. An advancing audio clock
// alone does not demonstrate that the requested frames reached the VO.
internal sealed class EnhancedPlaybackAudit
{
    private readonly record struct Sample(double Elapsed,double Position,long Drops,long Late,long Budget,long Generated);
    private Sample first,last;
    private int count;
    private double sourceFps;
    private string? failure;

    public void Observe(double elapsed,double position,double fps,string? drops,string? metadata,bool clockAbnormal)
    {
        if(!double.IsFinite(elapsed)||!double.IsFinite(position)||!double.IsFinite(fps)||fps<=0||
           !long.TryParse(drops,NumberStyles.None,CultureInfo.InvariantCulture,out var dropped)||string.IsNullOrEmpty(metadata))
            throw new InvalidDataException("Missing timing or VO counters");
        using var document=JsonDocument.Parse(metadata);
        var data=document.RootElement;
        long Counter(string name)=>long.Parse(data.GetProperty(name).ToString(),NumberStyles.None,CultureInfo.InvariantCulture);
        if(data.GetProperty("active").GetString()!="yes"||data.GetProperty("quality").GetString()!="high"||
           Counter("multiplier")!=3||Counter("delivery-multiplier")!=3)
            failure??="Expected active High 3x VFG";
        if(clockAbnormal)failure??="Abnormal playback clock";
        var current=new Sample(elapsed,position,dropped,Counter("late-skipped"),Counter("budget-skipped"),Counter("generated"));
        if(count++==0){first=current;sourceFps=fps;}
        else if(current.Elapsed<=last.Elapsed||current.Position<=last.Position||current.Drops<last.Drops||
            current.Late<last.Late||current.Budget<last.Budget||current.Generated<last.Generated||Math.Abs(sourceFps-fps)>.01)
            failure??="Playback stalled, resynchronized or lost counter continuity";
        last=current;
    }

    public Result Evaluate()
    {
        var mediaSeconds=last.Position-first.Position;
        var wallSeconds=last.Elapsed-first.Elapsed;
        var expected=mediaSeconds*sourceFps*3;
        var generated=last.Generated-first.Generated;
        var dropped=last.Drops-first.Drops;
        var late=last.Late-first.Late;
        var budget=last.Budget-first.Budget;
        var clockRate=wallSeconds>0?mediaSeconds/wallSeconds:0;
        var error=failure;
        if(count<2||expected<=0||clockRate is <.9 or >1.05)error??="Insufficient normal-speed playback";
        // Allow two synthetic frames across a sampling boundary, without
        // counting missing frames twice (late/budget also reduce generated).
        if(dropped+late+budget>expected*.005||generated+2<expected*2/3-expected*.005)
            error??="More than 0.5% of expected video frames lost";
        return new(error==null,error,count,wallSeconds,mediaSeconds,clockRate,sourceFps*3,generated,dropped,late,budget);
    }

    internal sealed record Result(bool Passed,string? Error,int Samples,double WallSeconds,double MediaSeconds,
        double ClockRate,double TargetFps,long Generated,long VoDrops,long LateSkipped,long BudgetSkipped);
}
