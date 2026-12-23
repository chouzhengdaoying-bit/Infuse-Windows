namespace Luma.Core;

// mpv's estimated filter rate can lag a reconfiguration or source resync.
// VFG has a native generation counter, so watch its progress instead.
public sealed class InterpolationWatchdog
{
    private ulong? previousGenerated;
    private DateTimeOffset? stalledSince;
    private double? previousPosition;
    private DateTimeOffset? lastTimelineAdvance;
    public void Reset() { previousGenerated=null;stalledSince=null;previousPosition=null;lastTimelineAdvance=null; }
    public bool Observe(DateTimeOffset now,bool playing,bool seeking,ulong? generated,double sourceFps,double estimatedFps,double? mediaPosition=null)
    {
        var progress=generated.HasValue?previousGenerated.HasValue&&generated.Value!=previousGenerated.Value:
            sourceFps>0&&estimatedFps>sourceFps*1.8;
        previousGenerated=generated;
        if(!playing||seeking){stalledSince=null;previousPosition=null;lastTimelineAdvance=null;return false;}
        if(mediaPosition is {} position)
        {
            // An audio endpoint can accept Start while neither its clock nor
            // its render buffer advances. Native backpressure then stops VFG
            // too; removing the filter cannot repair that output and prevents
            // recovery when the user selects a working audio device.
            if(double.IsFinite(position))
            {
                if(previousPosition is {} previous)
                {
                    if(position>previous+.00001)lastTimelineAdvance=now;
                    else if(position<previous-.05){stalledSince=null;lastTimelineAdvance=null;}
                }
                previousPosition=position;
            }
            else{previousPosition=null;lastTimelineAdvance=null;}
            // Cached position events need not change on every poll. Keep a
            // short grace period, but exclude a genuinely frozen timeline.
            if(lastTimelineAdvance==null||now-lastTimelineAdvance.Value>TimeSpan.FromSeconds(1))
            {stalledSince=null;return false;}
        }
        if(progress){stalledSince=now;return false;}
        stalledSince??=now;
        return now-stalledSince>=TimeSpan.FromSeconds(5);
    }
}
