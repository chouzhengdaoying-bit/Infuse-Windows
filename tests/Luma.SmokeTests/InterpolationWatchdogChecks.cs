using Luma.Core;

internal static class InterpolationWatchdogChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var start=DateTimeOffset.UnixEpoch;var monitor=new InterpolationWatchdog();
        bool timedOut=false;
        for(int i=0;i<120;i++)timedOut|=monitor.Observe(start.AddMilliseconds(i*100),true,false,(ulong)i,23.976,23.976);
        check(!timedOut,"native VFG progress survives a stale original-rate estimate");
        monitor.Reset();monitor.Observe(start,true,false,0,23.976,48);
        check(!monitor.Observe(start.AddSeconds(4),true,false,0,23.976,48)&&monitor.Observe(start.AddSeconds(5),true,false,0,23.976,48),"missing native VFG output still times out despite a stale high-rate estimate");
        monitor.Reset();monitor.Observe(start,true,false,24,24,48);
        check(!monitor.Observe(start.AddSeconds(4),true,false,0,24,24)&&!monitor.Observe(start.AddSeconds(8),true,false,0,24,24)&&monitor.Observe(start.AddSeconds(9),true,false,0,24,24),"native counter reset after resync receives a fresh bounded grace period");
        monitor.Reset();monitor.Observe(start,true,false,0,24,24);monitor.Observe(start.AddMinutes(1),false,false,0,24,24);
        check(!monitor.Observe(start.AddMinutes(2),true,false,0,24,24),"paused time is excluded from the interpolation watchdog");
        monitor.Reset();monitor.Observe(start,true,false,0,24,24);monitor.Observe(start.AddMinutes(1),true,true,0,24,24);
        check(!monitor.Observe(start.AddMinutes(2),true,false,0,24,24),"seek time is excluded from the interpolation watchdog");
        monitor.Reset();monitor.Observe(start,true,false,null,24,24);
        check(monitor.Observe(start.AddSeconds(5),true,false,null,24,24),"AMD original-rate fallback remains bounded without a native counter");
        monitor.Reset();timedOut=false;
        for(int i=0;i<12;i++)timedOut|=monitor.Observe(start.AddSeconds(i),true,false,null,24,48);
        check(!timedOut,"AMD doubled-rate output keeps the watchdog healthy");
        monitor.Reset();monitor.Observe(start,true,false,0,24,24);monitor.Reset();
        check(!monitor.Observe(start.AddMinutes(1),true,false,0,24,24),"new filters do not inherit a previous generation deadline");
        monitor.Reset();timedOut=false;
        for(int i=0;i<300;i++)timedOut|=monitor.Observe(start.AddMilliseconds(i*100),true,false,0,24,24,30);
        check(!timedOut,"a non-draining audio endpoint does not falsely disable interpolation on a frozen timeline");
        for(int i=0;i<90;i++)timedOut|=monitor.Observe(start.AddSeconds(30+i*.1),true,false,(ulong)i,24,72,30+i*.1);
        check(!timedOut,"interpolation recovers in place when the media clock resumes after an explicit output change");
        monitor.Reset();timedOut=false;
        for(int i=0;i<70;i++)timedOut|=monitor.Observe(start.AddMilliseconds(i*100),true,false,0,24,24,i*.1);
        check(timedOut,"missing generated frames still trigger fallback while the media timeline advances");
        monitor.Reset();timedOut=false;
        for(int i=0;i<150;i++)timedOut|=monitor.Observe(start.AddMilliseconds(i*100),true,false,0,24,24,Math.Min(i*.1,1));
        check(!timedOut,"buffering before a watchdog deadline excludes frozen media time from failure detection");
        monitor.Reset();timedOut=false;
        for(int i=0;i<60;i++)timedOut|=monitor.Observe(start.AddMilliseconds(i*100),true,false,(ulong)(i/10),24,72,i*.1);
        for(int i=0;i<45;i++)timedOut|=monitor.Observe(start.AddSeconds(6+i*.1),true,false,5,24,24,1+i*.1);
        check(!timedOut,"an unannounced backward time reset gives the resumed timeline its own bounded grace period");
    }
}
