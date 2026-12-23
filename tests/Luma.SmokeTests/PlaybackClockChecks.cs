using Luma.Core;
internal static class PlaybackClockChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var clock=new PlaybackClockHealth();
        for(int i=0;i<=180;i++)clock.Observe(i*.1,i*.1,1,true,false);
        check(!clock.Abnormal&&clock.Rate is >.99 and <1.01,"A real-time media clock remains healthy");
        clock.Reset();for(int i=0;i<=180;i++)clock.Observe(i*.1,i*.0645,1,true,false);
        check(clock.Abnormal&&clock.Rate is >.64 and <.65,"A sustained slow audio clock is detected independently of frame-drop counters");
        clock.Observe(18.1,12,1,false,false);check(clock.Rate==null&&!clock.Abnormal,"Pausing clears the clock observation window");
        for(int i=0;i<=180;i++)clock.Observe(20+i*.1,i*.05,.5,true,false);
        check(!clock.Abnormal&&clock.Rate is >.99 and <1.01,"Deliberate half-speed playback is not reported as a clock fault");
        clock.Observe(38.2,60,.5,true,true);check(clock.Rate==null&&!clock.Abnormal,"A seek discards stale clock samples");
        clock.Observe(40,60,1,true,false);clock.Observe(48,68,1,true,false);
        check(clock.Rate==null,"A long suspend or dispatcher gap starts a fresh clock interval");
    }
}
