namespace Luma.Core;

public readonly record struct SeekKeyRelease(bool Seek,bool Forward,double? RestoreSpeed);

// A press becomes a seek on release, or a temporary speed change after the threshold.
// OS key repeat never creates extra seeks or overwrites the speed to restore.
public sealed class PlaybackSeekGesture
{
    public static readonly TimeSpan HoldThreshold=TimeSpan.FromMilliseconds(350);
    private TimeSpan started;
    private double priorSpeed;
    public bool Active { get; private set; }
    public bool Holding { get; private set; }
    public bool Forward { get; private set; }

    public bool Begin(bool forward,TimeSpan now,double speed)
    {
        if(Active)return false;
        Active=true;Holding=false;Forward=forward;started=now;priorSpeed=speed;return true;
    }

    public bool TryHold(TimeSpan now)
    {
        if(!Active||Holding||now-started<HoldThreshold)return false;
        Holding=true;return true;
    }

    public SeekKeyRelease Release(TimeSpan now)
    {
        if(!Active)return default;
        var result=new SeekKeyRelease(!Holding&&now-started<HoldThreshold,Forward,Holding?priorSpeed:null);
        Active=false;Holding=false;return result;
    }

    public double? Cancel()
    {
        var restore=Active&&Holding?(double?)priorSpeed:null;
        Active=false;Holding=false;return restore;
    }
}
