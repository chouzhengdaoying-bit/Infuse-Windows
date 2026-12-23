namespace Luma.Core;

// Compare media time with monotonic wall time without changing playback
// speed or selecting an audio endpoint behind the user's back.
public sealed class PlaybackClockHealth
{
    private double started,lastWall,lastPosition,mediaAdvance,expectedAdvance;
    private bool sampling;
    private int abnormalWindows;
    public double? Rate {get;private set;}
    public bool Abnormal=>abnormalWindows>=2;
    public void Reset(){sampling=false;abnormalWindows=0;Rate=null;}
    public void Observe(double wall,double position,double speed,bool playing,bool seeking)
    {
        if(!playing||seeking||!double.IsFinite(position)||!double.IsFinite(speed)||speed<=0){Reset();return;}
        if(!sampling){sampling=true;started=lastWall=wall;lastPosition=position;mediaAdvance=expectedAdvance=0;return;}
        var elapsed=wall-lastWall;var advance=position-lastPosition;
        if(elapsed<=0)return;
        if(elapsed>2||advance<-.1||advance>Math.Max(1,elapsed*speed*2.5)){Reset();return;}
        lastWall=wall;lastPosition=position;mediaAdvance+=advance;expectedAdvance+=elapsed*speed;
        if(wall-started<8)return;
        Rate=expectedAdvance>0?mediaAdvance/expectedAdvance:null;
        abnormalWindows=Rate is <.85 or >1.15?abnormalWindows+1:0;
        started=wall;mediaAdvance=expectedAdvance=0;
    }
}
