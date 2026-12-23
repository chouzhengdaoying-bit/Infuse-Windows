namespace Luma.Core;

public enum PlaybackState { Closed, Ready, Playing, Paused, Ended, Failed }
public enum RenderBackend { D3D11 = 1 }
public enum FeatureAvailability { Unknown, Unavailable, RequiresIntegration, Available }
public record FeatureCapability(string Name, FeatureAvailability Availability, string Reason);
public record GpuAdapter(string Name, string DeviceId, string DriverVersion, bool IsNvidia);
public record NvidiaCapabilities(IReadOnlyList<GpuAdapter> Adapters, IReadOnlyList<FeatureCapability> Features);
public interface INvidiaCapabilityDetector { Task<NvidiaCapabilities> DetectAsync(CancellationToken ct = default); }
public record PlaybackTrack(string Id, string Label, string Language, string Codec, string Title = "");
public record Chapter(string Title, TimeSpan Start);
public record PlaybackSnapshot(PlaybackState State, TimeSpan Position, TimeSpan Duration, double Volume, double Speed, string Backend);
public record PlaybackOptions(RenderBackend Backend, bool RtxSuperResolution = false, bool RtxHdr = false,
    double StartSeconds = 0, string AudioLanguage = "auto", string SubtitleLanguage = "auto", bool Subtitles = true,
    bool Passthrough = false, bool Stereo = false, double Volume = .7, double Speed = 1, int CacheMegabytes = 128,
    IReadOnlyList<string>? HttpHeaders = null,string? GpuAdapter = null,bool Composition = false,
    string HdrOutput = "auto",bool AudioExclusive=false,bool AudioNormalize=false,
    VideoEnhancementMode? SuperResolutionMode=null,VideoEnhancementMode? RtxHdrMode=null,int OutputWidth=0,int OutputHeight=0,
    VideoEnhancementMode MotionInterpolationMode=VideoEnhancementMode.Disabled,VideoPresentationOptions? Presentation=null,
    bool UseGpuNext=false,bool DisplayHdrEnabled=false,bool NvidiaVfg=false,int FrameMultiplier=2,string VfgQuality="low",bool TrueHdrBeforeInterpolation=true,bool NvidiaSdk=false,
    VideoEnhancementMode? AmdSuperResolutionMode=null,VideoEnhancementMode? AmdHdrMode=null,double? DisplayPeakNits=null,string AudioDevice="auto",string? GpuLuid=null)
{
    public bool GpuNextRendering=>UseGpuNext;
}
public record VideoPresentationOptions(string Sync="audio",int QueueDepth=2);
public interface IPlayerController : IAsyncDisposable
{
    PlaybackSnapshot Snapshot { get; }
    event EventHandler<PlaybackSnapshot>? Changed;
    IReadOnlyList<PlaybackTrack> AudioTracks { get; }
    IReadOnlyList<PlaybackTrack> SubtitleTracks { get; }
    IReadOnlyList<Chapter> Chapters { get; }
    Task OpenAsync(MediaItem item, PlaybackOptions options, CancellationToken ct = default);
    Task PlayAsync();
    Task PauseAsync();
    Task SeekAsync(TimeSpan position);
    Task SetVolumeAsync(double volume);
    Task SetSpeedAsync(double speed);
    Task SelectAudioAsync(string id);
    Task SelectSubtitleAsync(string? id);
    Task CloseAsync();
}
