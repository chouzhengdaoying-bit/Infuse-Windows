using Luma.Infrastructure;
using System.Globalization;

internal static class LiveDisplayChecks
{
    public static void Run(Action<bool,string> check)
    {
        var now=DateTimeOffset.UtcNow;var rolling=new DisplayFrameRateProbe.RollingWindow(42,75);
        rolling.Add("Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenDisplayChange,PresentMode",now);
        void Frames(int pid,string chain,int start,int count,double rate,string mode="Hardware Composed: Independent Flip")
        {for(var i=start;i<start+count;i++)rolling.Add($"video,{pid},{chain},{(i/rate).ToString(CultureInfo.InvariantCulture)},{(1000/rate).ToString(CultureInfo.InvariantCulture)},{mode}",now);}
        Frames(42,"video",0,144,48);Frames(42,"ui",0,720,240,"Composed: Flip");Frames(99,"foreign",0,144,48);
        var first=rolling.Read(now);check(first.FramesPerSecond is {} f&&Math.Abs(f-48)<.001&&first.SwapChain=="video","live display filters foreign PID and UI chain");
        Frames(42,"video",216,160,72);var changed=rolling.Read(now);
        check(changed.FramesPerSecond is {} g&&Math.Abs(g-72)<.001&&changed.Samples<=145,"live display evicts old intervals and follows a changed rate");
        check(rolling.Read(now.AddSeconds(4)).FramesPerSecond==null,"live display never presents stale intervals as current");
        var empty=new DisplayFrameRateProbe.RollingWindow(42);empty.Add("Application,ProcessID,SwapChainAddress,TimeInSeconds,msBetweenDisplayChange,PresentMode",now);
        empty.Add("video,42,video,0,NaN,Composed: Flip",now);empty.Add("video,42,video,1,0,Composed: Flip",now);
        check(empty.Read(now).FramesPerSecond==null,"live display rejects malformed and insufficient samples");
    }
}
