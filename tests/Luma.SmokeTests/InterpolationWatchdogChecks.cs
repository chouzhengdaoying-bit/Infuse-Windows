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
    }
}
