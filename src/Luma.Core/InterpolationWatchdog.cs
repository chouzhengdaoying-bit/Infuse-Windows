namespace Luma.Core;

// mpv's estimated filter rate can lag a reconfiguration or source resync.
// VFG has a native generation counter, so watch its progress instead.
public sealed class InterpolationWatchdog
{
    private ulong? previousGenerated;
    private DateTimeOffset? stalledSince;
    public void Reset() { previousGenerated=null;stalledSince=null; }
    public bool Observe(DateTimeOffset now,bool playing,bool seeking,ulong? generated,double sourceFps,double estimatedFps)
    {
        var progress=generated.HasValue?previousGenerated.HasValue&&generated.Value!=previousGenerated.Value:
            sourceFps>0&&estimatedFps>sourceFps*1.8;
        previousGenerated=generated;
        if(!playing||seeking){stalledSince=null;return false;}
        if(progress){stalledSince=now;return false;}
        stalledSince??=now;
        return now-stalledSince>=TimeSpan.FromSeconds(5);
    }
}
