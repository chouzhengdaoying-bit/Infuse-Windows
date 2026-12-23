using System.Globalization;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text.Json;
using Luma.Core;
namespace Luma.Infrastructure;

/// <summary>libmpv owns demux, FFmpeg decoding, D3D11 rendering, WASAPI and subtitle timing.</summary>
public sealed partial class MpvPlayerController : IPlayerController
{
    private const string Library = "winfuse-mpv";
    private static readonly Lazy<nint> nativeModule=new(()=>NvidiaRtxVideoSdk.LoadModule(Path.Combine(AppContext.BaseDirectory,"NativeTools","mpv","libmpv-2.dll")));
    private readonly object gate = new();
    private readonly PlaybackClockHealth playbackClock=new();
    private bool automaticPresentationQueue;
    public double? PlaybackClockRate {get{lock(gate)return playbackClock.Rate;}}
    public bool PlaybackClockAbnormal {get{lock(gate)return playbackClock.Abnormal;}}
    private readonly SemaphoreSlim closeGate = new(1,1);
    private readonly object mutationQueueGate=new();
    private Task pendingMutation=Task.CompletedTask;
    private nint handle, window;
    private CancellationTokenSource? cancellation;
    private Task? polling;
    private TaskCompletionSource? loaded;
    private TaskCompletionSource? firstFrame;
    private long playbackRestarts;
    private Stopwatch? openClock;
    private readonly Dictionary<string,double> openTimings=[];
    public IReadOnlyDictionary<string,double> OpenTimings {get{lock(gate)return new Dictionary<string,double>(openTimings);}}
    private void MarkOpen(string phase){if(openClock!=null)openTimings.TryAdd(phase,openClock.Elapsed.TotalMilliseconds);}
    public long PlaybackRestarts=>Interlocked.Read(ref playbackRestarts);
    private PlaybackState state = PlaybackState.Closed;
    private string? error;
    private string? errorPrefix,containerRecovery;
    private bool containerErrorRecovered;
    private bool audioErrorPending;
    private double audioErrorPts=double.NaN;
    private static bool IsRecoverableAudioError(string? prefix,string? text)=>
        text?.Contains("Error decoding audio",StringComparison.OrdinalIgnoreCase)==true||
        (prefix=="ao"||prefix?.StartsWith("ao/",StringComparison.Ordinal)==true)&&
        text?.StartsWith("Failed to initialize audio driver '",StringComparison.Ordinal)==true;
    private MediaItem? enhancementMedia;
    private string appliedEnhancementFilter="";
    private string appliedVideoFilters="";
    private bool enhancementVerbose;
    private string? d3d11Device,d3d11Luid;
    private DateTimeOffset enhancementLogDeadline;
    private VideoEnhancementMode vsrMode,hdrMode;
    private bool nvidiaEnhancements;
    private bool? sourceHdrClassification;
    private uint lastSdkError;
    public string? RtxSdkFailure {get;private set;}
    public ulong RtxSdkVsrFrames {get;private set;}
    public ulong RtxSdkHdrFrames {get;private set;}
    public ulong SourceTrueHdrFrames {get;private set;}
    public ulong VfgSkippedFrames {get;private set;}
    private bool motionEligible,motionFilter,motionFailed;
    private bool trueHdrBeforeInterpolation=true;
    public bool NvidiaVfgRequested {get;private set;}
    public ulong VfgGeneratedFrames {get;private set;}
    public string? LastVfgMetadata {get;private set;}
    private int frameMultiplier=2;
    private string vfgQuality="low";
    public VariableRefreshStatus? VariableRefresh {get;private set;}
    private DateTimeOffset nextVrrCheck;
    private DateTimeOffset nextVfgStatusCheck;
    private readonly InterpolationWatchdog motionWatchdog=new();
    private string? motionFailure;
    public string? GpuAdapter {get;private set;}
    public bool GpuAdapterVerified {get;private set;}
    public string? GpuLuid {get;private set;}
    public bool UsesAdapter(DisplayAdapter? target)=>target!=null&&GpuAdapterVerified&&target.Luid==GpuLuid;
    public bool GpuNextRenderingRequested {get;private set;}
    public bool NvidiaSdkRequested {get;private set;}
    private bool displayHdrEnabled;
    public double SourceFrameRate {get;private set;}
    public bool IsNvidiaGpu=>GpuAdapter?.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)==true;
    public bool MotionInterpolationActive=>motionFilter&&!motionFailed&&(NvidiaVfgRequested?VfgGeneratedFrames>0:Volatile.Read(ref observedFilterFps)>SourceFrameRate*1.8&&SourceFrameRate>0);
    public string MotionInterpolationStatus=>motionFailed?"不可用，已恢复原帧率" : motionFilter ? NvidiaVfgRequested?MotionInterpolationActive?$"NVIDIA VFG · 请求 {frameMultiplier}×":"NVIDIA VFG · 正在检测":MotionInterpolationActive?"AMD 硬件插帧 · 2×":"AMD 硬件插帧 · 正在检测" : motionEligible&&Snapshot.Speed>1?"倍速时暂停插帧":motionResumePending?NvidiaVfgRequested?"NVIDIA VFG · 就绪":"AMD 硬件插帧 · 就绪":"关闭";
    public string? MotionInterpolationFailure=>motionFailure;
    private double? undoSeekPosition;
    private readonly SemaphoreSlim motionSeekGate=new(1,1);
    private bool motionSeekSuspended;
    private bool motionResumePending;
    private int motionWidth,motionHeight;
    private long motionSeekRevision;
    private Task motionSeekRestoration=Task.CompletedTask;
    public Task WaitForSeekFiltersAsync(){lock(gate)return motionSeekRestoration;}
    private long playbackGeneration;
    private long synchronousPropertyReads;
    [ThreadStatic] private static long currentThreadPropertyReads;
    public long SynchronousPropertyReads=>Interlocked.Read(ref synchronousPropertyReads);
    public static long CurrentThreadPropertyReads=>currentThreadPropertyReads;
    private readonly Queue<string> enhancementMessages=new();
    public VideoEnhancementDecision Enhancements {get;private set;}=new(false,false,1);
    public string EnhancementDiagnostics {get{lock(gate)return string.Join("\n",enhancementMessages);}}
    public bool DriverSuperResolutionAccepted {get;private set;}
    public bool DriverHdrAccepted {get;private set;}
    public bool PassthroughFallback {get;private set;}
    public string? LastError => error;
    public string? ActiveError {get{lock(gate)return state!=PlaybackState.Failed&&(containerErrorRecovered||IsRecoverableAudioError(errorPrefix,error)&&!audioErrorPending)?null:error;}}
    public string? RecoveryNotice {get{lock(gate)return state==PlaybackState.Failed?null:containerRecovery;}}
    public string AudioId => Read("aid") ?? "auto";
    public string SubtitleId => Read("sid") ?? "no";
    public string Decoder => Read("hwdec-current") ?? "";
    public string VideoOutput => Read("current-vo") ?? "";
    public string Version => Read("mpv-version") ?? "";
    public nint SwapChain => long.TryParse(Read("display-swapchain"),out var pointer)?(nint)pointer:0;
    public string AudioDevice => Read("audio-device") ?? "auto";
    public string AudioDevicesJson => Read("audio-device-list") ?? "";
    public PlaybackSnapshot Snapshot { get; private set; } = new(PlaybackState.Closed, TimeSpan.Zero, TimeSpan.Zero, .7, 1, "D3D11 / libmpv");
    public event EventHandler<PlaybackSnapshot>? Changed;
    public IReadOnlyList<PlaybackTrack> AudioTracks { get; private set; } = [];
    public IReadOnlyList<PlaybackTrack> SubtitleTracks { get; private set; } = [];
    public IReadOnlyList<Chapter> Chapters { get; private set; } = [];
    static MpvPlayerController()
    {
        NativeLibrary.SetDllImportResolver(typeof(MpvPlayerController).Assembly, (name, assembly, search) =>
            name == Library ? nativeModule.Value : nint.Zero);
    }
    public void AttachWindow(nint hwnd) => window = hwnd;
    public static void PreparePlaybackRuntime()=>_ = nativeModule.Value;
    public static void PrepareVfgRuntime(string executable)
    {
        NvidiaPlaybackProfile.PrepareVfg(executable);PreparePlaybackRuntime();NvidiaRtxVideoSdk.Prepare();
    }
    private PlaybackOptions? preparedOptions;
    private string[] preparedHeaders=[];
    private nint preparedWindow;
    public bool LastOpenReusedCore {get;private set;}
    public bool LastOpenReusedMedia {get;private set;}
    public IReadOnlyList<string> LastPreparationMiss {get;private set;}=[];
    private string? preparedMediaPath;
    private long preparedMediaRevision;
    private PlaybackOptions? preparedMediaOptions;
    private string[] preparedMediaHeaders=[];
    private string? openedMediaPath;
    private long openedMediaRevision;
    private PlaybackOptions? openedMediaOptions;
    private static PlaybackOptions MediaReusable(PlaybackOptions options)=>options with{Volume=0,OutputWidth=0,OutputHeight=0,HttpHeaders=null};
    private static long MediaRevision(MediaItem item)=>
        Path.IsPathFullyQualified(item.Path)&&!item.Path.StartsWith(@"\\")&&BluRayMedia.RevisionPath(item.Path) is {} path?File.GetLastWriteTimeUtc(path).Ticks:0;
    // A single paused, silent candidate is held only while its detail page is open.
    // Unlike an empty core, this also prepares the decoder, shaders and RTX models.
    public async Task PreloadAsync(MediaItem item,PlaybackOptions options,CancellationToken ct=default)
    {
        await OpenAsync(item,options with{Volume=0},ct);ct.ThrowIfCancellationRequested();
        var revision=await Task.Run(()=>MediaRevision(item),ct).WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        lock(gate){preparedMediaPath=item.Path;preparedMediaRevision=revision;preparedMediaOptions=MediaReusable(options);preparedMediaHeaders=options.HttpHeaders?.ToArray()??[];}
    }
    // Reuse the existing paused local movie while returning to its detail page.
    // The host must stay alive. A changed file, device or setting still requires
    // an ordinary open; this never changes quality to make a candidate match.
    public async Task<PlaybackSnapshot?> RetainPausedLocalMediaAsync(MediaItem item,PlaybackOptions options)
    {
        if(!Path.IsPathFullyQualified(item.Path)||item.Path.StartsWith(@"\\")||!options.NvidiaSdk)return null;
        var revision=await Task.Run(()=>MediaRevision(item));
        PlaybackSnapshot? retained=null;
        await QueueMutation(()=>
        {
            if(revision==0||openedMediaRevision!=revision||openedMediaPath!=item.Path||openedMediaOptions==null||preparedWindow!=window||
                (options.Composition&&SwapChain==0)||
                !GpuAdapterVerified||GpuAdapter!=options.GpuAdapter||options.GpuLuid!=null&&GpuLuid!=options.GpuLuid||motionFailed||RtxSdkFailure!=null||state is PlaybackState.Failed or PlaybackState.Ended||Read("eof-reached")=="yes"||Read("pause")!="yes"||
                (MediaReusable(openedMediaOptions) with{StartSeconds=0})!=(MediaReusable(options) with{StartSeconds=0})||
                !(openedMediaOptions.HttpHeaders??[]).SequenceEqual(options.HttpHeaders??[])||Math.Abs(Number("speed",Snapshot.Speed)-options.Speed)>.001)return;
            retained=Snapshot with{State=PlaybackState.Paused,Position=TimeSpan.FromSeconds(Math.Max(0,Number("time-pos",Snapshot.Position.TotalSeconds))),Speed=options.Speed};
            state=PlaybackState.Paused;observedPaused=true;observedPosition=retained.Position.TotalSeconds;Snapshot=retained;lastPublished=retained;
            preparedMediaPath=item.Path;preparedMediaRevision=revision;
            preparedMediaOptions=MediaReusable(options with{StartSeconds=retained.Position.TotalSeconds});preparedMediaHeaders=options.HttpHeaders?.ToArray()??[];
        });
        return retained;
    }
    private static PlaybackOptions Reusable(PlaybackOptions options)=>options with{StartSeconds=0,Volume=0,Speed=1,AudioLanguage="auto",SubtitleLanguage="auto",Subtitles=true,OutputWidth=0,OutputHeight=0,HttpHeaders=null};
    // Prepare an empty native core only. No media is loaded, decoded or played.
    public async Task PrepareAsync(PlaybackOptions options,CancellationToken ct=default)
    {
        if(!(options.GpuNextRendering||options.NvidiaSdk)||options.Composition||options.Backend!=RenderBackend.D3D11||window==0||options.GpuAdapter?.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)!=true)
            throw new NotSupportedException("后台内核预热需要原生 NVIDIA 播放窗口。");
        await CloseAsync();GpuNextRenderingRequested=options.GpuNextRendering;NvidiaSdkRequested=options.NvidiaSdk;displayHdrEnabled=options.DisplayHdrEnabled;
        try{await InitializeCoreAsync(options,true,ct);ct.ThrowIfCancellationRequested();lock(gate){preparedOptions=Reusable(options);preparedHeaders=options.HttpHeaders?.ToArray()??[];}}
        catch{await CloseAsync();throw;}
    }
    private Task InitializeCoreAsync(PlaybackOptions options,bool local,CancellationToken ct)
    {
        var targetWindow=window;
        return Task.Run(()=>
        {
            lock(gate)
            {
                ct.ThrowIfCancellationRequested();
            if(options.NvidiaSdk)NvidiaPlaybackProfile.PrepareVfg(Environment.ProcessPath!);
            handle=mpv_create();if(handle==0)throw new InvalidOperationException("无法创建播放内核。");
                MarkOpen("native-created");
                void Option(string name,string value) => Check(mpv_set_option_string(handle,name,value),name);
                Option("config","no");Option("load-scripts","no");Option("ytdl","no");
                // Disabling the user's mpv configuration also clears its default
                // cache directory. Keep both D3D11 backends' shader caches local
                // to this app so a change of scene need not recompile on replay.
                var appData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(!string.IsNullOrWhiteSpace(appData))
                    // mp_mkdirp splits parent directories on forward slashes only.
                    Option("gpu-shader-cache-dir",Path.Combine(appData,"Luma","shaders",options.GpuNextRendering?"gpu-next":"gpu").Replace('\\','/'));
                Option("wid",targetWindow.ToInt64().ToString(CultureInfo.InvariantCulture));
                Option("vo",options.GpuNextRendering?"gpu-next":"gpu");Option("gpu-api","d3d11");Option("gpu-context","d3d11");
                if(options.GpuNextRendering||options.NvidiaSdk||options.Presentation!=null)
                {
                    automaticPresentationQueue=options.Presentation==null;
                    var presentation=options.Presentation??new VideoPresentationOptions("audio",VfgQueueDepth(options.NvidiaVfg,options.FrameMultiplier,options.VfgQuality,options.GpuNextRendering));
                    Option("video-sync",presentation.Sync);
                    Option("swapchain-depth",Math.Clamp(presentation.QueueDepth,1,4).ToString(CultureInfo.InvariantCulture));

                }
                AmdSdkRequested=MotionInterpolationPolicy.IsAmd(options.GpuAdapter)&&(options.AmdSuperResolutionMode.HasValue||options.AmdHdrMode.HasValue);
                AmdSdkFailure=null;AmdSuperResolutionActive=AmdHdrActive=false;AmdSuperResolutionFrames=AmdHdrFrames=0;
                if(options.GpuNextRendering&&AmdSdkRequested)
                {
                    Option("glsl-shaders",AmdVideoSdk.ModulePath);
                    Option("glsl-shader-opts",AmdVideoSdk.Options(options.AmdSuperResolutionMode??VideoEnhancementMode.Disabled,options.AmdHdrMode??VideoEnhancementMode.Disabled,options.DisplayHdrEnabled));
                }
                else if(options.GpuNextRendering&&options.NvidiaSdk)
                {
                    NvidiaRtxVideoSdk.Prepare();
                    Option("glsl-shaders",NvidiaRtxVideoSdk.ModulePath);
                    Option("glsl-shader-opts",NvidiaRtxVideoSdk.Options(options.SuperResolutionMode??(options.RtxSuperResolution?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled),options.RtxHdrMode??(options.RtxHdr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled),options.DisplayHdrEnabled));
                }
                else if(options.NvidiaSdk)
                {
                    NvidiaRtxVideoSdk.Prepare();
                    var vsr=options.SuperResolutionMode??(options.RtxSuperResolution?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled);
                    Option("winfuse-vsr",(vsr==VideoEnhancementMode.Disabled?2:vsr==VideoEnhancementMode.Enabled?1:0).ToString(CultureInfo.InvariantCulture));
                }
                if(options.Composition){Option("d3d11-output-mode","composition");Option("d3d11-composition-size",$"{(options.OutputWidth>0?options.OutputWidth:1280)}x{(options.OutputHeight>0?options.OutputHeight:720)}");}
                var outputColor=options.HdrOutput=="auto"&&options.Composition&&options.GpuNextRendering?(options.DisplayHdrEnabled?"pq":"srgb"):options.HdrOutput;
                Option("d3d11-output-csp",outputColor);
                if(outputColor=="pq"){Option("d3d11-output-format","rgb10_a2");Option("target-trc","pq");Option("target-prim","bt.2020");}
                if(options.Composition&&options.GpuNextRendering)
                {
                    // Composition has no HWND output description. Auto hints are therefore
                    // disabled by mpv, and libplacebo resets the shared swapchain to SDR.
                    // Tag the swapchain with the same explicit transfer used by its pixels.
                    Option("target-colorspace-hint","yes");
                    if(outputColor=="srgb"){Option("target-trc","srgb");Option("target-prim","bt.709");}
                }
                Option("target-peak",MpvDisplayLuminance.TargetPeak(outputColor=="pq"?options.DisplayPeakNits:null));
                if(options.AudioExclusive)Option("audio-exclusive","yes");
                if(options.AudioNormalize)Option("af","lavfi=[loudnorm=I=-16:TP=-1.5:LRA=11]");
                if(options.GpuLuid is {Length:16} luid)Option("d3d11-adapter","luid:"+luid);
                else if(!string.IsNullOrWhiteSpace(options.GpuAdapter))Option("d3d11-adapter",options.GpuAdapter);
                if(options.HttpHeaders?.Count>0)Option("http-header-fields",string.Join(",",options.HttpHeaders));
                Option("hwdec",options.NvidiaSdk?"nvdec":MotionInterpolationPolicy.IsAmd(options.GpuAdapter)?"d3d11va":"auto-safe");Option("ao","wasapi");Option("osc","no");
                Option("audio-device",options.AudioDevice);
                Option("osd-level","0");Option("osd-bar","no");Option("terminal","no");
                if(MotionInterpolationPolicy.IsAmd(options.GpuAdapter)&&options.MotionInterpolationMode!=VideoEnhancementMode.Disabled)Option("d3d11va-zero-copy","yes");
                Option("hwdec-extra-frames","2");
                Option("hr-seek-framedrop","yes");Option("d3d11-sync-interval","1");
                // AppWindow owns borderless fullscreen; never request DXGI exclusive mode.
                Option("d3d11-exclusive-fs","no");Option("fullscreen","no");
                Option("input-default-bindings","no");Option("input-terminal","no");
                Option("idle","yes");Option("keep-open","yes");Option("pause","yes");
                var initialHdrMode=options.RtxHdrMode??(options.RtxHdr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled);
                var initialSourceHdr=options.TrueHdrBeforeInterpolation&&(initialHdrMode==VideoEnhancementMode.Enabled||initialHdrMode==VideoEnhancementMode.Automatic&&options.DisplayHdrEnabled);
                // The native stage checks NV12 SDR and excludes native HDR/DV.
                // Configure the first model correctly instead of immediately
                // discarding it after the renderer classifies the same source.
                appliedVideoFilters=options.NvidiaVfg&&options.Speed<=1?$"@winfuse_vfg:vfg=multiplier={FrameInterpolationSelection.ClampMultiplier(options.FrameMultiplier)}:quality={(options.VfgQuality is "medium" or "high"?options.VfgQuality:"low")}:suspend-fast=yes"+(initialSourceHdr?":truehdr=yes":""):options.NvidiaSdk&&initialSourceHdr?"@winfuse_vfg:vfg=multiplier=1:truehdr=yes":"";
                if(appliedVideoFilters.Length>0)Option("vf",appliedVideoFilters);
                Option("volume",(options.Volume*100).ToString(CultureInfo.InvariantCulture));
                Option("speed",options.Speed.ToString(CultureInfo.InvariantCulture));
                Option("cache",local?"no":"yes");
                if(local){Option("demuxer-readahead-secs","1");Option("demuxer-max-bytes","33554432");Option("demuxer-max-back-bytes","0");}
                else Option("demuxer-max-bytes",(options.CacheMegabytes*1024L*1024).ToString(CultureInfo.InvariantCulture));
                Option("audio-channels",options.Stereo?"stereo":"auto");
                if(options.Passthrough)Option("audio-spdif","ac3,dts,dts-hd,eac3,truehd");
                if(options.AudioLanguage!="auto")Option("alang",options.AudioLanguage);
                if(options.SubtitleLanguage!="auto")Option("slang",options.SubtitleLanguage);
                if(!options.Subtitles)Option("sid","no");
                if(options.StartSeconds>0)Option("start",options.StartSeconds.ToString(CultureInfo.InvariantCulture));
                Check(mpv_initialize(handle),"初始化");d3d11Device=d3d11Luid=null;mpv_request_log_messages(handle,"v");
                if(options.AudioDevice!="auto")
                {
                    using var endpoints=JsonDocument.Parse(Read("audio-device-list")??"[]");
                    if(!endpoints.RootElement.EnumerateArray().Any(x=>x.TryGetProperty("name",out var name)&&name.GetString()==options.AudioDevice))
                        Check(mpv_set_property_string(handle,"audio-device","auto"),"音频输出回退");
                }
                MarkOpen("native-initialized");
                preparedWindow=targetWindow;
            }
        },ct);
    }
    public async Task OpenAsync(MediaItem item, PlaybackOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool mediaReady;
        bool checkRevision;lock(gate)checkRevision=preparedMediaPath==item.Path;
        // Filesystem probes can stall on a sleeping/removable drive. Do them
        // outside the native-state lock and away from the pointer/UI thread.
        var revision=checkRevision?await Task.Run(()=>MediaRevision(item),ct).WaitAsync(ct):0;
        ct.ThrowIfCancellationRequested();
        lock(gate)
        {
            var misses=new List<string>();
            if(preparedMediaPath!=null)
            {
                if(preparedWindow!=window)misses.Add("Window");
                if(state!=PlaybackState.Paused)misses.Add("State");
                if(preparedMediaPath!=item.Path)misses.Add("MediaPath");
                if(preparedMediaRevision!=revision)misses.Add("MediaRevision");
                var incoming=MediaReusable(options);
                if(preparedMediaOptions!=null)
                    foreach(var property in typeof(PlaybackOptions).GetProperties())
                        if(property.Name!="HttpHeaders"&&!Equals(property.GetValue(preparedMediaOptions),property.GetValue(incoming)))misses.Add(property.Name);
                if(!preparedMediaHeaders.SequenceEqual(options.HttpHeaders??[]))misses.Add("Headers");
            }
            LastPreparationMiss=misses;
            mediaReady=handle!=0&&preparedWindow==window&&state==PlaybackState.Paused&&preparedMediaPath==item.Path&&preparedMediaRevision==revision
                &&preparedMediaOptions==MediaReusable(options)&&preparedMediaHeaders.SequenceEqual(options.HttpHeaders??[]);
            preparedMediaPath=null;preparedMediaOptions=null;preparedMediaHeaders=[];LastOpenReusedMedia=mediaReady;
        }
        if(mediaReady)
        {
            lock(gate){openClock=Stopwatch.StartNew();openTimings.Clear();LastOpenReusedCore=true;openedMediaOptions=options;MarkOpen("prepared-media");}
            await SetVolumeAsync(options.Volume);ct.ThrowIfCancellationRequested();
            lock(gate){MarkOpen("first-frame");MarkOpen("configured");}
            return;
        }
        bool reuse;lock(gate)reuse=handle!=0&&preparedWindow==window&&preparedOptions==Reusable(options)&&preparedHeaders.SequenceEqual(options.HttpHeaders??[]);
        if(!reuse)await CloseAsync();ct.ThrowIfCancellationRequested();
        lock(gate){openClock=Stopwatch.StartNew();openTimings.Clear();preparedOptions=null;LastOpenReusedCore=reuse;}
        if(options.Backend!=RenderBackend.D3D11)throw new NotSupportedException("仅支持 D3D11 播放后端。");
        if(options.NvidiaSdk&&options.GpuAdapter?.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)!=true)throw new NotSupportedException("NVIDIA 增强需要 NVIDIA 显卡。");
        GpuNextRenderingRequested=options.GpuNextRendering;NvidiaSdkRequested=options.NvidiaSdk;displayHdrEnabled=options.DisplayHdrEnabled;
        NvidiaVfgRequested=options.NvidiaVfg;frameMultiplier=FrameInterpolationSelection.ClampMultiplier(options.FrameMultiplier);vfgQuality=options.VfgQuality is "medium" or "high"?options.VfgQuality:"low";VfgGeneratedFrames=0;LastVfgMetadata=null;
        trueHdrBeforeInterpolation=options.TrueHdrBeforeInterpolation;
        if(window == 0)throw new InvalidOperationException("视频窗口尚未创建。");
        try
        {
            var source=await Task.Run(()=>
            {
                var disc=BluRayMedia.Device(item.Path);
                return (Local:Path.IsPathFullyQualified(item.Path)&&!item.Path.StartsWith(@"\\")&&(File.Exists(item.Path)||disc!=null&&!BluRayMedia.IsImage(item.Path)),Disc:disc,Path:disc!=null?"bd://longest":item.Path,Revision:MediaRevision(item));
            },ct).WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if(!reuse)await InitializeCoreAsync(options,source.Local,ct);
            else
            {
                await SetAsync("pause","yes");await SetVolumeAsync(options.Volume);await SetSpeedAsync(options.Speed);
                await SetAsync("start",options.StartSeconds.ToString(CultureInfo.InvariantCulture));
                await SetAsync("alang",options.AudioLanguage);await SetAsync("slang",options.SubtitleLanguage);
                await SetAsync("sid",options.Subtitles?"auto":"no");
                await SetAsync("cache",source.Local?"no":"yes");
                await SetAsync("demuxer-readahead-secs",source.Local?"1":"20");
                await SetAsync("demuxer-max-bytes",(source.Local?33554432L:options.CacheMegabytes*1024L*1024).ToString(CultureInfo.InvariantCulture));
                await SetAsync("demuxer-max-back-bytes",source.Local?"0":"16777216");
                lock(gate)MarkOpen("prepared-core");
            }
            await Task.Run(()=>
            {
            lock(gate)
            {
                ct.ThrowIfCancellationRequested();
                var initialHdrMode=options.RtxHdrMode??(options.RtxHdr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled);
                var initialSourceHdr=(options.NvidiaVfg||options.NvidiaSdk)&&options.TrueHdrBeforeInterpolation&&(initialHdrMode==VideoEnhancementMode.Enabled||initialHdrMode==VideoEnhancementMode.Automatic&&options.DisplayHdrEnabled);
                enhancementMedia=item;sourceHdrClassification=null;appliedEnhancementFilter="";enhancementVerbose=false;Enhancements=new(false,initialSourceHdr,1);enhancementMessages.Clear();DriverSuperResolutionAccepted=DriverHdrAccepted=false;
                lastSdkError=0;RtxSdkFailure=null;RtxSdkVsrFrames=RtxSdkHdrFrames=SourceTrueHdrFrames=VfgSkippedFrames=0;
                GpuAdapter=options.GpuAdapter;GpuLuid=null;GpuAdapterVerified=false;SourceFrameRate=0;motionEligible=motionFilter=motionFailed=false;motionFailure=null;motionWatchdog.Reset();
                error=null;errorPrefix=containerRecovery=null;containerErrorRecovered=false;audioErrorPending=false;audioErrorPts=double.NaN;undoSeekPosition=null;PassthroughFallback=false;state=PlaybackState.Ready;loaded=new(TaskCreationOptions.RunContinuationsAsynchronously);firstFrame=new(TaskCreationOptions.RunContinuationsAsynchronously);
                var events=ObservePlayback(options);cancellation=new();var eventToken=cancellation.Token;polling=Task.Run(()=>PollAsync(events,eventToken));
                if(source.Disc is {} disc)Check(mpv_set_property_string(handle,"bluray-device",disc),"蓝光目录");
                Command("loadfile",source.Path,"replace");
                MarkOpen("load-requested");
        }
            } ,ct);
            ct.ThrowIfCancellationRequested();
            var loadTask=loaded!.Task;var frameTask=firstFrame!.Task;
            await loadTask.WaitAsync(TimeSpan.FromSeconds(35),ct);
            // A failed passthrough device can stall playback-restart, so recover audio before waiting for the frame.
            if(options.Passthrough&&AudioTracks.Count>0)
            {
                for(int i=0;i<10&&!frameTask.IsCompleted&&string.IsNullOrEmpty(Read("current-ao"));i++)await Task.Delay(50,ct);
                if(string.IsNullOrEmpty(Read("current-ao")))
                {
                    var fallbackAudio=PlaybackLanguages.Preferred(AudioTracks,options.AudioLanguage,AudioId)??AudioTracks.FirstOrDefault(x=>x.Id==AudioId)??AudioTracks[0];
                    await SetAsync("audio-spdif","");await SelectAudioAsync("no");await SelectAudioAsync(fallbackAudio.Id);
                    for(int i=0;i<10&&string.IsNullOrEmpty(Read("current-ao"));i++)await Task.Delay(50,ct);
                    PassthroughFallback=Read("current-ao")=="wasapi";if(PassthroughFallback){lock(gate)error=null;}
                }
            }
            // FILE_LOADED can arrive before a hardware decoder has produced its first frame.
            await frameTask.WaitAsync(TimeSpan.FromSeconds(35),ct);
            // Unknown/unprobed Dolby Vision sources must also retain gpu-next's
            // color mapping, even when the default renderer is D3D11.
            var decodedMatrix=Read("video-dec-params/colormatrix")??"";
            if(!options.GpuNextRendering&&(decodedMatrix.Contains("dolby",StringComparison.OrdinalIgnoreCase)||decodedMatrix.Contains("dovi",StringComparison.OrdinalIgnoreCase)))
            {
                await CloseAsync();await OpenAsync(item,options with{UseGpuNext=true},ct);return;
            }
            lock(gate)
            {
                var gpu=SwapChainAdapter();
                var actual=gpu?.Name??d3d11Device;
                GpuLuid=gpu?.Luid??d3d11Luid;
                if(options.GpuLuid is {Length:>0} required&&GpuLuid!=required)
                    throw new IOException("The video device no longer matches the connected display.");
                if(actual!=null&&options.GpuAdapter is {Length:>0} requested&&!string.Equals(actual,requested,StringComparison.OrdinalIgnoreCase))throw new IOException("目标显卡当前不可用："+requested+"。实际设备为 "+actual+"，请重新选择可用显卡。");
                GpuAdapter=actual??options.GpuAdapter;GpuAdapterVerified=actual!=null;

            }
            await ConfigureMotionInterpolationAsync(options.MotionInterpolationMode);
            await ConfigureEnhancementsAsync(options.SuperResolutionMode??(options.RtxSuperResolution?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled),
                options.RtxHdrMode??(options.RtxHdr?VideoEnhancementMode.Enabled:VideoEnhancementMode.Disabled),
                IsNvidiaGpu);
            if(PlaybackLanguages.Preferred(AudioTracks,options.AudioLanguage,AudioId) is {} audio)await SelectAudioAsync(audio.Id);
            if(options.Subtitles&&options.SubtitleLanguage!="auto")await SelectSubtitleAsync(PlaybackLanguages.Preferred(SubtitleTracks,options.SubtitleLanguage,SubtitleId)?.Id);
            lock(gate){openedMediaPath=item.Path;openedMediaRevision=source.Revision;openedMediaOptions=options;MarkOpen("configured");}
        }
        catch { await CloseAsync();throw; }
    }
    private async Task PollAsync(SemaphoreSlim events,CancellationToken ct)
    {
        PeriodicTimer? timer=null;var backlog=false;
        try
        {
            while(!ct.IsCancellationRequested)
            {
                // Playing progress is coalesced to 150 ms. Paused controls wake immediately, with no property polling.
                // A bounded drain must not strand startup log/property events for
                // a full second. Keep draining in batches, yielding between them.
                if(backlog)await Task.Yield();
                else if(state==PlaybackState.Playing){timer??=new(TimeSpan.FromMilliseconds(150));await timer.WaitForNextTickAsync(ct);}
                else{timer?.Dispose();timer=null;await events.WaitAsync(1000,ct);}
                backlog=false;
                while(events.Wait(0)){}
                PlaybackSnapshot value;
                lock(gate)
                {
                    if(handle==0)return;
                    for(int i=0;i<64;i++)
                    {
                        var pointer=mpv_wait_event(handle,0);if(pointer==0)break;
                        var e=Marshal.PtrToStructure<MpvEvent>(pointer);if(e.Id==0)break;
                        if(i==63)backlog=true;
                        if(e.Id==22)ReadObservedProperty(e);
                        else if(e.Id==21){Interlocked.Increment(ref playbackRestarts);MarkOpen("first-frame");firstFrame?.TrySetResult();}
                        else if(e.Id==8){ReadTracks();state=PlaybackState.Paused;MarkOpen("file-loaded");loaded?.TrySetResult();}
                        else if(e.Id==7&&e.Data!=0)
                        {
                            var end=Marshal.PtrToStructure<EndFile>(e.Data);
                            if(end.Reason==4){error=NativeError(end.Error);errorPrefix=null;containerErrorRecovered=false;state=PlaybackState.Failed;var failure=new IOException("视频无法打开："+error);loaded?.TrySetException(failure);firstFrame?.TrySetException(failure);}
                            else if(end.Reason==0)state=PlaybackState.Ended;
                        }
                        else if(e.Id==2&&e.Data!=0)
                        {
                            var log=Marshal.PtrToStructure<LogMessage>(e.Data);var text=Marshal.PtrToStringUTF8(log.Text)?.Trim()??"";
                            var prefix=Marshal.PtrToStringUTF8(log.Prefix)??"";
                            if(prefix.StartsWith("vo/",StringComparison.Ordinal)&&(text.StartsWith("Device Name:",StringComparison.Ordinal)||text.StartsWith("LUID:",StringComparison.Ordinal)))
                            {
                                foreach(var line in text.Split('\n',StringSplitOptions.TrimEntries))
                                {
                                    if(line.StartsWith("Device Name:",StringComparison.Ordinal))d3d11Device=line[12..].Trim();
                                    if(line.StartsWith("LUID:",StringComparison.Ordinal))d3d11Luid=line[5..].Trim().ToLowerInvariant();
                                }
                            }
                            if(prefix.Contains("d3d11vpp",StringComparison.Ordinal))
                            {
                                if(enhancementMessages.Count>=16)enhancementMessages.Dequeue();enhancementMessages.Enqueue(text);
                                if(text.Contains("NVIDIA RTX Super Resolution enabled.",StringComparison.Ordinal))DriverSuperResolutionAccepted=true;
                                if(text.Contains("NVIDIA RTX Video HDR enabled.",StringComparison.Ordinal))DriverHdrAccepted=true;
                            }
                            if(log.LogLevel<=20)
                            {
                                RecordPlaybackError(prefix,text);
                            }
                            if(motionFilter&&log.LogLevel<=30&&(prefix.Contains("amf",StringComparison.OrdinalIgnoreCase)||prefix.Contains("vfg",StringComparison.OrdinalIgnoreCase)||text.Contains("filter amf_frc",StringComparison.OrdinalIgnoreCase)))
                            {motionFailed=true;motionFailure=text;}
                        }
                    }
                    if(enhancementVerbose&&(DateTimeOffset.UtcNow>=enhancementLogDeadline||(!Enhancements.SuperResolution||DriverSuperResolutionAccepted)&&(!Enhancements.RtxHdr||DriverHdrAccepted)))
                    {mpv_request_log_messages(handle,"error");enhancementVerbose=false;}
                    // Filter metadata is a synchronous core command. Repeated
                    // 150 ms diagnostics can contend with a 14 ms High inference;
                    // counters need only a one-second snapshot during playback.
                    if((NvidiaVfgRequested||NvidiaSdkRequested)&&appliedVideoFilters.Contains("@winfuse_vfg:",StringComparison.Ordinal))
                    {if(DateTimeOffset.UtcNow>=nextVfgStatusCheck){ReadVfgStatusLocked();nextVfgStatusCheck=DateTimeOffset.UtcNow.AddSeconds(1);}}
                    else SourceTrueHdrFrames=VfgSkippedFrames=0;
                    if(NvidiaSdkRequested)ReadRtxSdkStatusLocked();
                    if(AmdSdkRequested)ReadAmdSdkStatusLocked();
                    if(IsNvidiaGpu&&DateTimeOffset.UtcNow>=nextVrrCheck)
                    {VariableRefresh=NvidiaVariableRefreshRate.Read(window);nextVrrCheck=DateTimeOffset.UtcNow.AddSeconds(2);}
                    if(state is not (PlaybackState.Ready or PlaybackState.Failed or PlaybackState.Closed))
                        state=observedEof?PlaybackState.Ended:observedPaused?PlaybackState.Paused:PlaybackState.Playing;
                    if(motionFilter)
                    {
                        if(motionWatchdog.Observe(DateTimeOffset.UtcNow,state==PlaybackState.Playing,observedSeeking,NvidiaVfgRequested?VfgGeneratedFrames:null,SourceFrameRate,observedFilterFps,observedPosition))
                        {motionFailed=true;motionFailure??="未检测到插帧输出，已恢复原帧率。";}
                        if(motionFailed){motionFilter=false;ApplyVideoFiltersLocked();}
                    }
                    playbackClock.Observe(Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency,observedPosition,observedSpeed,state==PlaybackState.Playing,observedSeeking);
                    var position=TimeSpan.FromSeconds(observedPosition);var duration=TimeSpan.FromSeconds(observedDuration);
                    if(Snapshot.State==state&&Snapshot.Position==position&&Snapshot.Duration==duration&&Snapshot.Volume==observedVolume/100&&Snapshot.Speed==observedSpeed&&Snapshot.Backend==observedBackend)continue;
                    value=new(state,position,duration,observedVolume/100,observedSpeed,observedBackend);
                    Snapshot=value;
                }
                if(value!=lastPublished){lastPublished=value;Changed?.Invoke(this,value);}
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        finally{timer?.Dispose();}
    }
    private PlaybackSnapshot? lastPublished;
    public Task ConfigureEnhancementsAsync(VideoEnhancementMode vsr,VideoEnhancementMode hdr,bool nvidia,bool? displayHdr=null)
    {
        lock(gate)
        {
            if(handle==0)return Task.CompletedTask;
            if(displayHdr.HasValue)displayHdrEnabled=displayHdr.Value;
            vsrMode=vsr;hdrMode=hdr;nvidiaEnhancements=nvidia&&!MotionInterpolationPolicy.IsAmd(GpuAdapter);
            if((NvidiaVfgRequested||NvidiaSdkRequested)&&appliedVideoFilters.Contains("@winfuse_vfg:",StringComparison.Ordinal))ReadVfgStatusLocked();
            var width=(int)Number("video-dec-params/w",enhancementMedia?.Technical?.Width??0);
            var height=(int)Number("video-dec-params/h",enhancementMedia?.Technical?.Height??0);
            var sourceHdr=VideoEnhancementPolicy.IsHdr(Read("video-dec-params/gamma"))??VideoEnhancementPolicy.IsHdr(enhancementMedia?.Technical?.Hdr);
            // The renderer now sees PQ after source conversion. Its source-format
            // flag must not reclassify the original SDR file as native HDR on a
            // resize, display change, or enhancement toggle.
            if(sourceHdr==null&&SourceTrueHdrFrames>0)sourceHdr=false;
            sourceHdr??=sourceHdrClassification;
            if(NvidiaSdkRequested&&sourceHdr==null)sourceHdr=NvidiaRtxVideoSdk.Read().Reserved switch{1=>true,2=>false,_=>null};
            if(NvidiaSdkRequested&&sourceHdr==null)sourceHdr=VideoEnhancementPolicy.IsHdr(Read("video-params/gamma"));
            if(sourceHdr.HasValue)sourceHdrClassification=sourceHdr;
            var output=(Read("d3d11-composition-size")??"").Split('x');
            var targetWidth=output.Length==2&&int.TryParse(output[0],out var ow)?ow:0;
            var targetHeight=output.Length==2&&int.TryParse(output[1],out var oh)?oh:0;
            var decision=VideoEnhancementPolicy.Resolve(vsr,hdr,nvidiaEnhancements,width,height,sourceHdr,targetWidth,targetHeight,displayHdrEnabled);
            if(GpuNextRenderingRequested&&NvidiaSdkRequested)
            {
                Check(mpv_set_property_string(handle,"glsl-shader-opts",NvidiaRtxVideoSdk.Options(vsr,hdr,displayHdrEnabled)),"NVIDIA 增强设置");
                appliedEnhancementFilter="";DriverSuperResolutionAccepted=DriverHdrAccepted=false;
                Enhancements=decision;ApplyVideoFiltersLocked();return Task.CompletedTask;
            }
            if(NvidiaSdkRequested)
            {
                Check(mpv_set_property_string(handle,"winfuse-vsr",(vsr==VideoEnhancementMode.Disabled?2:vsr==VideoEnhancementMode.Enabled?1:0).ToString(CultureInfo.InvariantCulture)),"NVIDIA D3D11 超分设置");
                appliedEnhancementFilter="";DriverSuperResolutionAccepted=DriverHdrAccepted=false;
                Enhancements=decision;ApplyVideoFiltersLocked();return Task.CompletedTask;
            }
            decision=decision with{RtxHdr=false};
            if(decision.Filter!=appliedEnhancementFilter)
            {
                DriverSuperResolutionAccepted=DriverHdrAccepted=false;enhancementMessages.Clear();
                Check(mpv_request_log_messages(handle,decision.Filter.Length>0?"v":"error"),"增强状态日志");
                enhancementVerbose=decision.Filter.Length>0;enhancementLogDeadline=DateTimeOffset.UtcNow+TimeSpan.FromSeconds(5);
                appliedEnhancementFilter=decision.Filter;
                ApplyVideoFiltersLocked();
            }
            Enhancements=decision;
        }
        return Task.CompletedTask;
    }
    private void ReadRtxSdkStatusLocked()
    {
        var sdk=NvidiaRtxVideoSdk.Read();RtxSdkVsrFrames=sdk.VsrFrames;RtxSdkHdrFrames=sdk.HdrFrames+SourceTrueHdrFrames;
        DriverSuperResolutionAccepted=Enhancements.SuperResolution&&(sdk.Active&1)!=0&&sdk.VsrFrames>0;
        DriverHdrAccepted=Enhancements.RtxHdr&&(((sdk.Active&2)!=0&&sdk.HdrFrames>0)||SourceTrueHdrFrames>0);
        if(sdk.Error!=0&&sdk.Error!=lastSdkError)
        {
            lastSdkError=sdk.Error;RtxSdkFailure=$"RTX Video 不可用（0x{sdk.Error:X8}），已恢复普通画面。";
            if(enhancementMessages.Count>=16)enhancementMessages.Dequeue();enhancementMessages.Enqueue(RtxSdkFailure);
        }
    }
    private void ReadVfgStatusLocked()
    {
        // Read one metadata snapshot for both stages. The renderer automatically
        // bypasses SDR conversion when preprocessing has already produced PQ.
        SourceTrueHdrFrames=VfgSkippedFrames=0;
        try
        {
            var snapshot=Read("vf-metadata/winfuse_vfg");
            if(!string.IsNullOrEmpty(snapshot)&&snapshot!="{}")LastVfgMetadata=snapshot;
            using var metadata=JsonDocument.Parse(snapshot??"{}");
            var root=metadata.RootElement;
            static ulong Count(JsonElement root,string key)=>root.TryGetProperty(key,out var value)&&ulong.TryParse(value.ToString(),out var count)?count:0;
            VfgGeneratedFrames=Count(root,"generated");
            VfgSkippedFrames=Count(root,"late-skipped")+Count(root,"budget-skipped");
            if(root.TryGetProperty("active",out var active)&&active.GetString()=="yes")SourceTrueHdrFrames=Count(root,"truehdr-preprocessed");
            if(root.TryGetProperty("error",out var error)&&error.GetString() is {Length:>0} failure){motionFailed=true;motionFailure=failure;}
        }
        catch(JsonException) { }
    }
    private void ApplyVideoFiltersLocked()
    {
        // A native HDR/DV frame ignores the source-conversion flag. Retaining
        // that inert initial flag avoids reloading the identical native model.
        var nativeBypassFlag=sourceHdrClassification==true&&hdrMode!=VideoEnhancementMode.Disabled&&appliedVideoFilters.Contains(":truehdr=yes",StringComparison.Ordinal);
        // The native hot path pauses generation at fast rates but retains
        // the conversion/model state used by a held seek key. Avoid building
        // a new model when the file itself was first opened in fast mode.
        var keepVfg=NvidiaVfgRequested && motionEligible && !motionFailed && !motionSeekSuspended &&
            appliedVideoFilters.Contains(":suspend-fast=yes",StringComparison.Ordinal);
        var motionStage=motionFilter || keepVfg?NvidiaVfgRequested?$"@winfuse_vfg:vfg=multiplier={frameMultiplier}:quality={vfgQuality}:suspend-fast=yes"+(trueHdrBeforeInterpolation&&(Enhancements.RtxHdr||nativeBypassFlag)?":truehdr=yes":""):MotionInterpolationPolicy.FilterFor(SourceFrameRate,motionWidth,motionHeight):NvidiaSdkRequested&&trueHdrBeforeInterpolation&&Enhancements.RtxHdr?"@winfuse_vfg:vfg=multiplier=1:truehdr=yes":"";
        var filters=string.Join(',',new[]{motionStage,appliedEnhancementFilter}.Where(x=>x.Length>0));
        if(filters==appliedVideoFilters)return;
        Check(mpv_set_property_string(handle,"vf",filters),"视频处理");appliedVideoFilters=filters;
        if(!filters.Contains("@winfuse_vfg:",StringComparison.Ordinal))SourceTrueHdrFrames=VfgSkippedFrames=0;
    }
    public Task ConfigureVfgAsync(bool enabled,int multiplier=2,string quality="low")
    {
        lock(gate)
        {
            NvidiaVfgRequested=enabled;frameMultiplier=FrameInterpolationSelection.ClampMultiplier(multiplier);vfgQuality=quality is "medium" or "high"?quality:"low";VfgGeneratedFrames=0;LastVfgMetadata=null;
            if(handle!=0&&automaticPresentationQueue)Check(mpv_set_property_string(handle,"swapchain-depth",VfgQueueDepth(enabled,frameMultiplier,vfgQuality,GpuNextRenderingRequested).ToString(CultureInfo.InvariantCulture)),"视频呈现队列");
        }
        return ConfigureMotionInterpolationAsync(VideoEnhancementMode.Disabled);
    }
    // A second present surface removes avoidable producer/consumer stalls in
    // gpu-next High 3x. The classic SDR renderer showed no useful queue gain
    // in its ABBA comparison, so it retains the original one-surface policy.
    private static int VfgQueueDepth(bool enabled,int multiplier,string quality,bool gpuNext)=>gpuNext&&enabled&&multiplier>=3&&quality=="high"?2:1;
    public Task ConfigureMotionInterpolationAsync(VideoEnhancementMode mode)
    {
        lock(gate)
        {
            if(handle==0)return Task.CompletedTask;
            if(SourceFrameRate<=0){SourceFrameRate=Number("container-fps",0);if(SourceFrameRate<=0)SourceFrameRate=enhancementMedia?.Technical?.FrameRate??0;if(SourceFrameRate<=0)SourceFrameRate=Number("estimated-vf-fps",0);}
            motionWidth=(int)Number("video-dec-params/w",0);motionHeight=(int)Number("video-dec-params/h",0);
            motionEligible=NvidiaVfgRequested?IsNvidiaGpu&&NvidiaSdkRequested&&SourceFrameRate>0&&SourceFrameRate<120&&motionWidth>=32&&motionHeight>=32:MotionInterpolationPolicy.IsAmd(GpuAdapter)&&MotionInterpolationPolicy.Eligible(mode,SourceFrameRate,motionWidth,motionHeight);
            motionFailed=false;motionFailure=null;motionWatchdog.Reset();
            motionSeekRevision++;motionSeekSuspended=motionResumePending=false;
            motionFilter=motionEligible&&Number("speed",1)<=1;
            ApplyVideoFiltersLocked();
        }
        return Task.CompletedTask;
    }
    private void ReadTracks()
    {
        try
        {
            using var tracks=JsonDocument.Parse(Read("track-list")??"[]");
            using var chapters=JsonDocument.Parse(Read("chapter-list")??"[]");
            static string Field(JsonElement item,string key)=>item.TryGetProperty(key,out var value)?value.ValueKind==JsonValueKind.String?value.GetString()??"":value.ToString():"";
            var audioList=new List<PlaybackTrack>();var subtitleList=new List<PlaybackTrack>();
            foreach(var item in tracks.RootElement.EnumerateArray())
            {
                var id=Field(item,"id");var lang=Field(item,"lang");var title=Field(item,"title");var codec=Field(item,"codec");var channels=Field(item,"demux-channel-count");
                var label=$"{id}. "+string.Join(" · ",new[]{title,lang,codec,channels.Length>0?channels+" 声道":""}.Where(x=>x.Length>0));
                var track=new PlaybackTrack(id,label,lang,codec,title);
                if(Field(item,"type")=="audio")audioList.Add(track);else if(Field(item,"type")=="sub")subtitleList.Add(track);
            }
            AudioTracks=audioList;SubtitleTracks=subtitleList;
            Chapters=chapters.RootElement.EnumerateArray().Select((item,i)=>new Chapter(Field(item,"title") is {Length:>0} title?title:$"章节 {i+1}",
                TimeSpan.FromSeconds(item.TryGetProperty("time",out var time)&&time.ValueKind==JsonValueKind.Number&&time.TryGetDouble(out var seconds)&&double.IsFinite(seconds)?seconds:0))).ToArray();
            return;
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException){} // Older cores can expose a human-readable node string.
        var audio=new List<PlaybackTrack>();var subtitles=new List<PlaybackTrack>();
        for(int i=0;i<(int)Number("track-list/count",0);i++)
        {
            string Prop(string name)=>Read($"track-list/{i}/{name}")??"";
            var lang=Prop("lang");var title=Prop("title");var codec=Prop("codec");var id=Prop("id");
            var label=$"{id}. "+string.Join(" · ",new[]{title,lang,codec,Prop("demux-channel-count") is {Length:>0} ch?ch+" 声道":""}.Where(x=>x.Length>0));
            var track=new PlaybackTrack(id,label,lang,codec,title);
            if(Prop("type")=="audio")audio.Add(track);else if(Prop("type")=="sub")subtitles.Add(track);
        }
        AudioTracks=audio;SubtitleTracks=subtitles;
        Chapters=Enumerable.Range(0,(int)Number("chapter-list/count",0)).Select(i=>new Chapter(Read($"chapter-list/{i}/title")??$"章节 {i+1}",TimeSpan.FromSeconds(Number($"chapter-list/{i}/time",0)))).ToArray();
    }
    private static string NativeError(int code)=>Marshal.PtrToStringUTF8(mpv_error_string(code))??code.ToString();
    private static void Check(int code,string context){if(code<0)throw new InvalidOperationException(context+"："+NativeError(code));}
    public string? Read(string name)
    {
        lock(gate){if(handle==0)return null;Interlocked.Increment(ref synchronousPropertyReads);currentThreadPropertyReads++;var data=mpv_get_property_string(handle,name);if(data==0)return null;try{return Marshal.PtrToStringUTF8(data);}finally{mpv_free(data);}}
    }
    public (string DevicesJson,string SelectedDevice) ReadAudioDeviceState()
    {
        // Both values must belong to the same native session. Read is
        // reentrant under this gate; close/open cannot interleave them.
        lock(gate)return (Read("audio-device-list")??"[]",Read("audio-device")??"auto");
    }
    private double Number(string name,double fallback)
    {
        lock(gate){if(handle==0)return fallback;Interlocked.Increment(ref synchronousPropertyReads);currentThreadPropertyReads++;return mpv_get_property_double(handle,name,5,out var n)>=0&&double.IsFinite(n)?n:fallback;}
    }
    // Enqueue in caller order without waiting on decoder/GPU work on the UI
    // thread. Operations from a closed session cannot affect its replacement.
    private Task QueueMutation(Action mutation)
    {
        var generation=Volatile.Read(ref playbackGeneration);
        lock(mutationQueueGate)return pendingMutation=RunMutationAsync(pendingMutation,generation,mutation);
    }
    private async Task RunMutationAsync(Task previous,long generation,Action mutation)
    {
        try{await previous.ConfigureAwait(false);}catch(Exception){}
        await Task.Run(()=>{lock(gate){if(handle!=0&&generation==playbackGeneration)mutation();}}).ConfigureAwait(false);
    }
    public Task SetAsync(string name,string value)=>QueueMutation(()=>{Check(mpv_set_property_string(handle,name,value),name);if(name=="audio-device")playbackClock.Reset();});
    private void Command(params string[] args)
    {
        lock(gate)
        {
            if(handle==0)return;var strings=args.Select(Marshal.StringToCoTaskMemUTF8).ToArray();var argv=Marshal.AllocHGlobal((strings.Length+1)*IntPtr.Size);
            try{for(int i=0;i<strings.Length;i++)Marshal.WriteIntPtr(argv,i*IntPtr.Size,strings[i]);Marshal.WriteIntPtr(argv,strings.Length*IntPtr.Size,0);Check(mpv_command(handle,argv),args[0]);}
            finally{Marshal.FreeHGlobal(argv);foreach(var s in strings)Marshal.FreeCoTaskMem(s);}
        }
    }
    public async Task PlayAsync(){await ResumeSeekInterpolationAsync();await SetAsync("pause","no");}
    public async Task PauseAsync()
    {
        PlaybackSnapshot? paused=null;
        await QueueMutation(()=>
        {
            // Pause and publish its state as one queued operation. A play
            // command must not slip between the native write and this cache.
            Check(mpv_set_property_string(handle,"pause","yes"),"pause");
            // Keep VFG and its HDR conversion alive while paused. Removing the
            // filter refreshes the displayed frame and needlessly reloads the
            // model on resume. Its native seek reset retains matching GPU models.
            if(!NvidiaVfgRequested&&motionFilter&&!motionSeekSuspended)
            {motionFilter=false;motionResumePending=motionEligible&&!motionFailed;motionWatchdog.Reset();ApplyVideoFiltersLocked();}
            observedPosition=Number("time-pos",observedPosition);observedPaused=true;
            paused=Snapshot with {State=PlaybackState.Paused,Position=TimeSpan.FromSeconds(observedPosition)};
            Snapshot=paused;lastPublished=paused;
        });
        if(paused!=null&&Snapshot==paused)Changed?.Invoke(this,paused);
    }
    private void RememberSeekPosition(){lock(gate)undoSeekPosition=Number("time-pos",Snapshot.Position.TotalSeconds);}
    public Task SeekAsync(TimeSpan position){RememberSeekPosition();return SeekCommandAsync("seek",Math.Clamp(position.TotalSeconds,0,Math.Max(0,Snapshot.Duration.TotalSeconds-.05)).ToString(CultureInfo.InvariantCulture),"absolute+exact");}
    public Task SeekRelativeAsync(double seconds,bool exact=false){RememberSeekPosition();return SeekCommandAsync("seek",seconds.ToString(CultureInfo.InvariantCulture),exact?"relative+exact":"relative+keyframes");}
    private async Task SeekCommandAsync(params string[] args)
    {
        long generation,revision;bool suspend;
        lock(gate){generation=playbackGeneration;revision=++motionSeekRevision;suspend=!NvidiaVfgRequested&&(motionFilter||motionSeekSuspended);}
        if(!suspend){await CommandAsync(args);return;}
        await motionSeekGate.WaitAsync();
        try
        {
            await Task.Run(()=>{lock(gate){if(handle==0||generation!=playbackGeneration)return;motionSeekSuspended=true;if(motionFilter){motionFilter=false;ApplyVideoFiltersLocked();}}});
            lock(gate){if(handle==0||generation!=playbackGeneration)return;}
            await CommandAsync(args);
            lock(gate){if(generation==playbackGeneration)motionSeekRestoration=RestoreSeekFiltersAsync(generation,revision);}
        }
        finally{motionSeekGate.Release();}
    }
    private async Task RestoreSeekFiltersAsync(long generation,long revision)
    {
        if(DeferPausedSeekInterpolation(generation,revision))return;
        // Present the sought source frame first; a burst of seeks rebuilds AMF only once.
        await Task.Delay(160).ConfigureAwait(false);
        for(var i=0;i<100;i++)
        {
            lock(gate){if(handle==0||generation!=playbackGeneration||revision!=motionSeekRevision)return;if(!IsSeeking)break;}
            await Task.Delay(10).ConfigureAwait(false);
        }
        lock(gate)
        {
            if(handle==0||generation!=playbackGeneration||revision!=motionSeekRevision)return;
            if(DeferPausedSeekInterpolation(generation,revision))return;
            motionSeekSuspended=false;motionFilter=motionEligible&&!motionFailed&&Number("speed",1)<=1;motionWatchdog.Reset();
            try{ApplyVideoFiltersLocked();}catch(InvalidOperationException ex){motionFilter=false;motionFailed=true;motionFailure=ex.Message;try{ApplyVideoFiltersLocked();}catch(InvalidOperationException){}}
        }
    }
    private bool DeferPausedSeekInterpolation(long generation,long revision)
    {
        lock(gate)
        {
            if(handle==0||generation!=playbackGeneration||revision!=motionSeekRevision)return true;
            if(Read("pause")!="yes")return false;
            motionSeekSuspended=false;motionResumePending=motionEligible&&!motionFailed;return true;
        }
    }
    private Task ResumeSeekInterpolationAsync()
    {
        return QueueMutation(()=>
        {
            if(!motionResumePending||motionSeekSuspended||Number("speed",1)>1)return;
            motionResumePending=false;motionFilter=motionEligible&&!motionFailed;motionWatchdog.Reset();
            try{ApplyVideoFiltersLocked();}catch(InvalidOperationException ex){motionFilter=false;motionFailed=true;motionFailure=ex.Message;try{ApplyVideoFiltersLocked();}catch(InvalidOperationException){}}
        });
    }
    public async Task FrameStepAsync(bool backwards=false)
    {
        await ResumeSeekInterpolationAsync();
        // Play-one-frame can pause after filling the reserve but before the VO
        // has presented that frame. Seek mode indexes from the visible timestamp.
        if (!backwards && NvidiaVfgRequested && motionFilter && frameMultiplier == 3 && vfgQuality == "high")
            await CommandAsync("frame-step", "1", "seek");
        else
            await CommandAsync(backwards ? "frame-back-step" : "frame-step");
    }
    public Task UndoSeekAsync()=>undoSeekPosition is {} position?SeekAsync(TimeSpan.FromSeconds(position)):Task.CompletedTask;
    public bool IsSeeking=>Read("seeking")=="yes";
    // UI refreshes use the property event; synchronous reads remain available
    // for native seek coordination, which needs a fresh query.
    public bool IsSeekingObserved=>Volatile.Read(ref observedSeeking);
    public double ObservedFilterFrameRate=>Volatile.Read(ref observedFilterFps);
    public async Task ResizeOutputAsync(int width,int height)
    {
        await SetAsync("d3d11-composition-size",$"{width}x{height}");
        await ConfigureEnhancementsAsync(vsrMode,hdrMode,nvidiaEnhancements);
    }
    private Task CommandAsync(params string[] args)
    {
        long generation;lock(gate)generation=playbackGeneration;
        return Task.Run(()=>
    {
        lock(gate)
        {
            if(handle==0||generation!=playbackGeneration)return;
            var values=args.Select(Marshal.StringToCoTaskMemUTF8).ToArray();var argv=Marshal.AllocHGlobal((values.Length+1)*IntPtr.Size);
            try{for(int i=0;i<values.Length;i++)Marshal.WriteIntPtr(argv,i*IntPtr.Size,values[i]);Marshal.WriteIntPtr(argv,values.Length*IntPtr.Size,0);Check(mpv_command_async(handle,0,argv),args[0]);}
            finally{Marshal.FreeHGlobal(argv);foreach(var value in values)Marshal.FreeCoTaskMem(value);}
        }
        });
    }
    public Task SetVolumeAsync(double volume)=>SetAsync("volume",(Math.Clamp(volume,0,1)*100).ToString(CultureInfo.InvariantCulture));
    public async Task<PlaybackSnapshot> CaptureResumeStateAsync()
    {
        var resume=Snapshot;
        // A property event can lag a completed speed/pause command. Serialize
        // with those commands and read the live core before replacing it.
        await QueueMutation(()=>
        {
            if(handle==0)return;
            resume=Snapshot with{Position=TimeSpan.FromSeconds(Math.Max(0,Number("time-pos",Snapshot.Position.TotalSeconds))),
                Speed=Number("speed",Snapshot.Speed),Volume=Number("volume",Snapshot.Volume*100)/100,
                State=Read("eof-reached")=="yes"?PlaybackState.Ended:Read("pause")=="yes"?PlaybackState.Paused:PlaybackState.Playing};
        });
        return resume;
    }
    public Task SetSpeedAsync(double speed)
    {
        speed=Math.Clamp(speed,.25,4);
        return QueueMutation(()=>
        {
            var enable=motionEligible&&!motionFailed&&speed<=1&&!motionSeekSuspended&&(!motionResumePending||Read("pause")!="yes");
            if(enable)motionResumePending=false;
            if(enable!=motionFilter){motionFilter=enable;motionWatchdog.Reset();ApplyVideoFiltersLocked();}
            Check(mpv_set_property_string(handle,"speed",speed.ToString(CultureInfo.InvariantCulture)),"播放速度");
        });
    }
    public Task SelectAudioAsync(string id)=>SetAsync("aid",id);
    public Task SelectSubtitleAsync(string? id)=>SetAsync("sid",id??"no");
    public Task AddSubtitleAsync(string path,string? title=null,string? language=null)=>QueueMutation(()=>{Command("sub-add",path,"select",title??Path.GetFileName(path),language??"");ReadTracks();});
    public Task ScreenshotAsync(string path)=>QueueMutation(()=>Command("screenshot-to-file",path,"video"));
    public Task ReloadAudioAsync()=>QueueMutation(()=>{var id=AudioId;if(id is {Length:>0}&&id!="no"){Check(mpv_set_property_string(handle,"aid","no"),"aid");Check(mpv_set_property_string(handle,"aid",id),"aid");}});
    public Task ChapterAsync(bool forward){RememberSeekPosition();return SeekCommandAsync("add","chapter",forward?"1":"-1");}
    public async Task CloseAsync()
    {
        await closeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var stop=await Task.Run(()=>
            {
                lock(gate){cancellation?.Cancel();return (Cancellation:cancellation,Polling:polling);}
            }).ConfigureAwait(false);
            Exception? pollingFailure=null;
            if(stop.Polling!=null)try{await stop.Polling.ConfigureAwait(false);}catch(Exception ex){pollingFailure=ex;}
            nint detached;WakeupCallback? wakeup;bool retainVideoModules;
            lock(gate)
            {
                polling=null;cancellation=null;stop.Cancellation?.Dispose();
                retainVideoModules=NvidiaSdkRequested&&(RtxSdkVsrFrames>0||SourceTrueHdrFrames>0);
                detached=handle;handle=0;preparedOptions=null;preparedHeaders=[];preparedWindow=0;preparedMediaPath=null;preparedMediaOptions=null;preparedMediaHeaders=[];openedMediaPath=null;openedMediaOptions=null;openedMediaRevision=0;wakeup=eventWakeup;eventWakeup=null;
                playbackGeneration++;motionSeekRevision++;motionSeekSuspended=motionResumePending=false;
                loaded?.TrySetCanceled();firstFrame?.TrySetCanceled();
                motionEligible=motionFilter=motionFailed=false;GpuNextRenderingRequested=NvidiaSdkRequested=NvidiaVfgRequested=false;VfgGeneratedFrames=0;
                DriverSuperResolutionAccepted=DriverHdrAccepted=false;RtxSdkVsrFrames=RtxSdkHdrFrames=SourceTrueHdrFrames=VfgSkippedFrames=0;RtxSdkFailure=null;
                AmdSdkRequested=AmdSuperResolutionActive=AmdHdrActive=false;AmdSuperResolutionFrames=AmdHdrFrames=0;AmdSdkFailure=null;
                d3d11Device=d3d11Luid=null;motionFailure=null;motionWatchdog.Reset();GpuAdapter=null;GpuLuid=null;GpuAdapterVerified=false;
                VariableRefresh=null;nextVrrCheck=nextVfgStatusCheck=default;
                state=PlaybackState.Closed;AudioTracks=[];SubtitleTracks=[];Chapters=[];enhancementMedia=null;
                lastPublished=null;Snapshot=Snapshot with{State=PlaybackState.Closed};
            }
            // Detach before teardown: render-thread shutdown may wait on the HWND's
            // UI thread, whose property reads must never wait on our gate here.
            if(detached!=0)await Task.Run(()=>
            {
                mpv_set_wakeup_callback(detached,null,0);
                try { if(retainVideoModules)NvidiaRtxVideoSdk.RetainLoadedVideoModules(); }
                finally { mpv_terminate_destroy(detached); }
                GC.KeepAlive(wakeup);
            }).ConfigureAwait(false);
            if(pollingFailure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(pollingFailure).Throw();
        }
        finally{closeGate.Release();}
    }
    public async ValueTask DisposeAsync()=>await CloseAsync();
    [StructLayout(LayoutKind.Sequential)]private struct MpvEvent{public int Id,Error;public ulong Reply;public nint Data;}
    [StructLayout(LayoutKind.Sequential)]private struct EndFile{public int Reason,Error;}
    [StructLayout(LayoutKind.Sequential)]private struct LogMessage{public nint Prefix,Level,Text;public int LogLevel;}
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern nint mpv_create();
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_initialize(nint h);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern void mpv_terminate_destroy(nint h);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_set_option_string(nint h,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,[MarshalAs(UnmanagedType.LPUTF8Str)]string value);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_set_property_string(nint h,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,[MarshalAs(UnmanagedType.LPUTF8Str)]string value);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern nint mpv_get_property_string(nint h,[MarshalAs(UnmanagedType.LPUTF8Str)]string name);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern void mpv_free(nint p);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_command(nint h,nint args);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_command_async(nint h,ulong reply,nint args);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern nint mpv_wait_event(nint h,double timeout);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern nint mpv_error_string(int code);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]private static extern int mpv_request_log_messages(nint h,[MarshalAs(UnmanagedType.LPUTF8Str)]string level);
}
