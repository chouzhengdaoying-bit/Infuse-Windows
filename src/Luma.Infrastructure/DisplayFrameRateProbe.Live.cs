using System.Diagnostics;
using System.Globalization;

namespace Luma.Infrastructure;

public static partial class DisplayFrameRateProbe
{
    public sealed record LiveReading(double? FramesPerSecond,int Samples,string? SwapChain,DateTimeOffset MeasuredAt);
    public sealed class RollingWindow(int processId,double expectedMaximum=0)
    {
        private sealed record Sample(double Time,double Interval,bool Independent);
        private sealed class Chain {public readonly List<Sample> Samples=[];public DateTimeOffset Arrival;}
        private readonly Dictionary<string,Chain> chains=[];
        private Dictionary<string,int> columns=new(StringComparer.OrdinalIgnoreCase);
        private readonly object gate=new();
        public void Add(string line,DateTimeOffset arrived)
        {
            var values=Csv(line);
            lock(gate)
            {
                if(values.Contains("SwapChainAddress",StringComparer.OrdinalIgnoreCase)&&values.Contains("MsBetweenDisplayChange",StringComparer.OrdinalIgnoreCase))
                {columns=values.Select((name,index)=>(name,index)).ToDictionary(x=>x.name,x=>x.index,StringComparer.OrdinalIgnoreCase);return;}
                string Field(string key)=>columns.TryGetValue(key,out var index)&&index<values.Length?values[index]:"";
                if(!int.TryParse(Field("ProcessID"),out var pid)||pid!=processId)return;
                if(!double.TryParse(Field("MsBetweenDisplayChange"),NumberStyles.Float,CultureInfo.InvariantCulture,out var interval)||!double.IsFinite(interval)||interval<=0||interval>1000)return;
                var milliseconds=columns.ContainsKey("TimeInMs");
                if(!double.TryParse(Field(milliseconds?"TimeInMs":"TimeInSeconds"),NumberStyles.Float,CultureInfo.InvariantCulture,out var time)||!double.IsFinite(time))return;
                if(!milliseconds)time*=1000;
                var key=Field("SwapChainAddress");if(key.Length==0)return;
                if(!chains.TryGetValue(key,out var chain))
                {
                    if(chains.Count>=16)chains.Remove(chains.MinBy(x=>x.Value.Arrival).Key);
                    chains[key]=chain=new();
                }
                chain.Arrival=arrived;chain.Samples.Add(new(time,interval,Field("PresentMode").Contains("Independent Flip",StringComparison.Ordinal)));
                chain.Samples.RemoveAll(x=>x.Time<time-2000);
                if(chain.Samples.Count>4096)chain.Samples.RemoveRange(0,chain.Samples.Count-4096);
            }
        }
        public LiveReading Read(DateTimeOffset now)
        {
            lock(gate)
            {
                var candidates=chains.Where(x=>now-x.Value.Arrival<TimeSpan.FromSeconds(3)).Select(x=>new{Key=x.Key,Rows=x.Value.Samples})
                    .Where(x=>x.Rows.Count>=8&&x.Rows[^1].Time-x.Rows[0].Time>=750)
                    .Select(x=>new{ x.Key,Count=x.Rows.Count,Fps=1000/x.Rows.Average(y=>y.Interval),Independent=x.Rows.Count(y=>y.Independent)>x.Rows.Count/2})
                    .Where(x=>double.IsFinite(x.Fps)&&x.Fps>=1&&x.Fps<=1000&&(expectedMaximum<=0||x.Fps<=expectedMaximum*1.15)).ToArray();
                if(candidates.Any(x=>x.Independent))candidates=candidates.Where(x=>x.Independent).ToArray();
                var ordered=candidates.OrderByDescending(x=>x.Count).ToArray();
                if(ordered.Length==0||ordered.Length>1&&ordered[1].Count>ordered[0].Count*.8&&Math.Abs(ordered[1].Fps-ordered[0].Fps)>2)return new(null,0,null,now);
                return new(ordered[0].Fps,ordered[0].Count,ordered[0].Key,now);
            }
        }
    }
    public static async Task WatchAsync(string executable,int processId,double expectedMaximum,Action<LiveReading> publish,CancellationToken ct)
    {
        if(!File.Exists(executable))throw new FileNotFoundException("Display collector unavailable",executable);
        var session="Winfuse-Fps-"+Guid.NewGuid().ToString("N");
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var argument in new[]{"--process_id",processId.ToString(CultureInfo.InvariantCulture),"--output_stdout","--no_console_stats","--v1_metrics","--exclude_dropped","--no_track_gpu","--no_track_input","--terminate_on_proc_exit","--session_name",session,"--set_circular_buffer_size","1024"})info.ArgumentList.Add(argument);
        using var process=new Process{StartInfo=info};using var ticking=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var window=new RollingWindow(processId,expectedMaximum);Task? updates=null;
        try
        {
            process.Start();var errors=process.StandardError.ReadToEndAsync(ct);
            updates=PublishAsync();
            while(await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is {} line)
                if(line.Length<8192)window.Add(line,DateTimeOffset.UtcNow);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);await errors.ConfigureAwait(false);
            if(!ct.IsCancellationRequested)throw new IOException("Display collector stopped before the panel closed.");
        }
        finally
        {
            ticking.Cancel();
            try{if(updates!=null)try{await updates.ConfigureAwait(false);}catch(OperationCanceledException){}}
            finally{await StopCollectorAsync(executable,session,process).ConfigureAwait(false);}
        }
        async Task PublishAsync()
        {
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));
            while(await timer.WaitForNextTickAsync(ticking.Token).ConfigureAwait(false))publish(window.Read(DateTimeOffset.UtcNow));
        }
    }
    private static async Task StopCollectorAsync(string executable,string session,Process process)
    {
        try
        {
            if(process.Id<=0||process.HasExited)return;
            var stopInfo=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true};
            foreach(var argument in new[]{"--session_name",session,"--terminate_existing_session","--no_console_stats","--no_csv"})stopInfo.ArgumentList.Add(argument);
            using var stop=Process.Start(stopInfo);
            if(stop!=null)
            {
                try{await stop.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);}
                catch(TimeoutException){if(!stop.HasExited)stop.Kill();}
            }
            if(!process.HasExited)process.Kill();
        }
        catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
    }
}
