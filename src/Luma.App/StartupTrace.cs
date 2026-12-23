using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace Luma.App;

// Opt-in local measurement; normal launches neither create nor write a log.
internal static class StartupTrace
{
    private static readonly Stopwatch clock=Stopwatch.StartNew();
    // Diagnostic mode is fixed for this process. Normal artwork/navigation
    // events must not probe the filesystem on every trace call.
    private static readonly bool marker=File.Exists(Path.Combine(AppContext.BaseDirectory,".timing-qa"));
    private static readonly string? environmentPath=Environment.GetEnvironmentVariable("WINFUSE_TIMING_REPORT");
    private static string? path=>environmentPath??(marker?Path.Combine(AppContext.BaseDirectory,"timing-qa.jsonl"):null);
    private static readonly Channel<(string Path,string Line)> writes=Channel.CreateUnbounded<(string,string)>(new UnboundedChannelOptions{SingleReader=true,AllowSynchronousContinuations=false});
    private static readonly Task writer=Task.Run(async()=>
    {
        await foreach(var entry in writes.Reader.ReadAllAsync())
            try{if(environmentPath!=null||marker)await File.AppendAllTextAsync(entry.Path,entry.Line);}
            catch(IOException){}catch(UnauthorizedAccessException){}
    });
    private static void Write(string line){var target=path;if(!string.IsNullOrWhiteSpace(target))writes.Writer.TryWrite((target,line+Environment.NewLine));}
    public static bool LocalQa=>marker||!string.IsNullOrWhiteSpace(path)&&Environment.GetEnvironmentVariable("WINFUSE_QA_LOCAL")=="1";
    public static bool Enabled=>!string.IsNullOrWhiteSpace(path);
    public static void Mark(string phase)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        Write(JsonSerializer.Serialize(new {phase,elapsedMilliseconds=clock.Elapsed.TotalMilliseconds}));
    }
    public static void Mark(string phase,object data)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        Write(JsonSerializer.Serialize(new {phase,elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,data}));
    }
    public static void RecordOpenTimings(IReadOnlyDictionary<string,double> phases)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        Write(JsonSerializer.Serialize(new {phase="player-core-timings",elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,phases}));
    }
    public static void RecordDuration(string phase,double durationMilliseconds)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        Write(JsonSerializer.Serialize(new {phase,elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,durationMilliseconds}));
    }
    private static string? lastVrr;
    private static string? lastInterpolation;
    private static double lastPerformanceSample;
    private static int performanceSampleBusy;
    public static void RecordInterpolation(Luma.Infrastructure.MpvPlayerController player)
    {
        if(string.IsNullOrWhiteSpace(path))return;
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,".performance-qa"))&&clock.Elapsed.TotalSeconds-lastPerformanceSample>=5&&Interlocked.CompareExchange(ref performanceSampleBusy,1,0)==0)
        {
            lastPerformanceSample=clock.Elapsed.TotalSeconds;
            _=Task.Run(()=>
            {
                try
                {
                    var snapshot=player.Snapshot;var position=snapshot.Position.TotalSeconds;
                    var observed=player.ObservedDiagnostics;
                    // Diagnostics must not issue synchronous core reads during
                    // the performance run they measure. Use event/status caches.
                    var data=new{position,speed=snapshot.Speed,state=snapshot.State.ToString(),observed,generated=player.VfgGeneratedFrames,sourceHdr=player.SourceTrueHdrFrames,
                        skipped=player.VfgSkippedFrames,vsr=player.RtxSdkVsrFrames,hdr=player.RtxSdkHdrFrames,
                        adapter=player.GpuAdapter,verified=player.GpuAdapterVerified,amdSr=player.AmdSuperResolutionFrames,amdHdr=player.AmdHdrFrames,
                        failure=player.MotionInterpolationFailure,sdkFailure=player.RtxSdkFailure??player.AmdSdkFailure,vfgMetadata=player.LastVfgMetadata};
                    Mark("player-performance-sample",data);
                }
                catch(Exception ex) when(ex is InvalidOperationException or ObjectDisposedException){Mark("player-performance-sample-unavailable");}
                finally{Interlocked.Exchange(ref performanceSampleBusy,0);}
            });
        }
        var active=player.MotionInterpolationActive;var failure=player.MotionInterpolationFailure;
        var state=$"{player.NvidiaVfgRequested}/{active}/{failure}/{player.DriverSuperResolutionAccepted}/{player.DriverHdrAccepted}";
        if(state==lastInterpolation)return;lastInterpolation=state;
        Write(JsonSerializer.Serialize(new{phase="player-enhancement-state",elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,
            requested=player.NvidiaVfgRequested,active,failure,generated=player.VfgGeneratedFrames,
            vsrActive=player.DriverSuperResolutionAccepted,trueHdrActive=player.DriverHdrAccepted}));
    }
    public static void RecordVrr(Luma.Infrastructure.VariableRefreshStatus? status)
    {
        var target=path;if(string.IsNullOrWhiteSpace(target)||status==null)return;
        var record=JsonSerializer.Serialize(status);if(record==lastVrr)return;lastVrr=record;
        Write(JsonSerializer.Serialize(new{phase="player-vrr",elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,status}));
    }
}
