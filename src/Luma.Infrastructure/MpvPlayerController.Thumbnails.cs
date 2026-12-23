using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Luma.Core;
namespace Luma.Infrastructure;

public sealed partial class MpvPlayerController
{
    public static ThumbnailSession CreateThumbnailSession(MediaItem item,IReadOnlyList<string>? headers=null,int width=320,bool hardwareDecoding=false)=>new(item,headers,width,hardwareDecoding);
    public static async Task CreateThumbnailAsync(MediaItem item,double seconds,string outputPath,IReadOnlyList<string>? headers=null,CancellationToken ct=default)
    {await using var session=CreateThumbnailSession(item,headers);await session.CreateAsync(seconds,outputPath,ct);}

    // One paused decoder per active hover session. Audio, subtitles, scripts and read-ahead are disabled.
    public sealed class ThumbnailSession : IAsyncDisposable
    {
        private readonly MediaItem item;
        private readonly IReadOnlyList<string>? headers;
        private readonly int width;
        private readonly bool hardwareDecoding;
        private readonly SemaphoreSlim gate=new(1,1);
        private readonly string temporary=Path.Combine(Path.GetTempPath(),"Winfuse-preview-"+Guid.NewGuid().ToString("N"));
        private nint preview;
        private bool loaded,disposed;
        private double? decodedPosition;
        private string? decodedImage;
        private double decodedRequest;
        private bool decodedFast;
        public int DecoderCreations {get;private set;}
        public int DecodedFrames {get;private set;}
        public ThumbnailSession(MediaItem item,IReadOnlyList<string>? headers,int width=320,bool hardwareDecoding=false){this.item=item;this.headers=headers;this.width=Math.Clamp(width,160,1280);this.hardwareDecoding=hardwareDecoding;}
        public async Task PrepareAsync(double seconds,CancellationToken ct=default)
        {
            // Pay decoder/device setup once, alongside opening or running playback.
            var path=Path.Combine(temporary,"warm.jpg");
            await CreateFastAsync(seconds,path,ct);
            // Retain the prepared frame so an immediate request at the same position can reuse it.
        }
        public async Task<double> CreateFastAsync(double seconds,string outputPath,CancellationToken ct=default)
        {
            await gate.WaitAsync(ct);
            try{ObjectDisposedException.ThrowIf(disposed,this);return await Task.Run(()=>Decode(Math.Max(0,seconds),outputPath,ct,true),ct);}
            catch(OperationCanceledException){throw;}
            catch{await ResetAsync();throw;}
            finally{gate.Release();}
        }
        public async Task CreateAsync(double seconds,string outputPath,CancellationToken ct=default)
        {
            await gate.WaitAsync(ct);
            try{ObjectDisposedException.ThrowIf(disposed,this);await Task.Run(()=>Decode(Math.Max(0,seconds),outputPath,ct),ct);}
            catch(OperationCanceledException){throw;}
            catch{await ResetAsync();throw;}
            finally{gate.Release();}
        }
        public async Task<double> CreateBestAvailableAsync(double seconds,string outputPath,CancellationToken ct=default)
        {
            await gate.WaitAsync(ct);
            try{ObjectDisposedException.ThrowIf(disposed,this);return await Task.Run(()=>Decode(Math.Max(0,seconds),outputPath,ct,allowApproximate:true),ct);}
            catch(OperationCanceledException){throw;}
            catch{await ResetAsync();throw;}
            finally{gate.Release();}
        }
        private void Command(params string[] values)
        {
            var strings=values.Select(Marshal.StringToCoTaskMemUTF8).ToArray();var argv=Marshal.AllocHGlobal((strings.Length+1)*IntPtr.Size);
            try{for(int i=0;i<strings.Length;i++)Marshal.WriteIntPtr(argv,i*IntPtr.Size,strings[i]);Marshal.WriteIntPtr(argv,strings.Length*IntPtr.Size,0);Check(mpv_command(preview,argv),"预览操作");}
            finally{Marshal.FreeHGlobal(argv);foreach(var value in strings)Marshal.FreeCoTaskMem(value);}
        }
        private async Task ResetAsync()
        {
            var detached=preview;preview=0;loaded=false;decodedPosition=null;decodedImage=null;
            if(detached!=0)await Task.Run(()=>mpv_terminate_destroy(detached));
        }
        private void Initialize(double seconds)
        {
            Directory.CreateDirectory(temporary);preview=mpv_create();if(preview==0)throw new IOException("无法创建预览解码器。");DecoderCreations++;
            void Option(string name,string value)=>Check(mpv_set_option_string(preview,name,value),name);
            Option("config","no");Option("load-scripts","no");Option("ytdl","no");Option("input-terminal","no");
            Option("vo","image");Option("vo-image-format","jpg");Option("vo-image-jpeg-quality",width>320?"85":"65");Option("vo-image-outdir",temporary);
            Option("audio","no");Option("sub","no");
            // Small previews must not reserve a second graphics decoder and
            // its full-resolution surfaces alongside the enhanced main player.
            var software=!hardwareDecoding;
            Option("hwdec",software?"no":"d3d11va-copy");Option("hwdec-extra-frames","0");Option("vd-lavc-threads",software?item.Technical?.Width>=3000?"4":"2":"1");
            // Artwork is an SDR JPEG. PQ/HLG code values must be converted in
            // linear light before encoding, rather than clipped by swscale.
            var transfer=item.Technical?.Hdr?.Contains("HLG",StringComparison.OrdinalIgnoreCase)==true?"arib-std-b67":"smpte2084";
            // Some remuxes initially advertise an unknown colour matrix before
            // the first decoded frame. State the HDR signal at this conversion
            // boundary so zscale can build its graph before that frame arrives.
            var toneMap=VideoEnhancementPolicy.IsHdr(item.Technical?.Hdr)==true
                ?$",zscale=tin={transfer}:min=bt2020nc:pin=bt2020:rin=limited:t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=full,format=yuvj420p":"";
            Option("vf",$"lavfi=[scale={width}:-2:flags=fast_bilinear{toneMap}]");
            Option("cache","no");Option("demuxer-max-bytes","8388608");Option("demuxer-readahead-secs","0");
            Option("idle","yes");Option("keep-open","yes");Option("pause","yes");Option("network-timeout","8");
            Option("start",seconds.ToString(CultureInfo.InvariantCulture));
            if(BluRayMedia.Root(item.Path) is {} disc)Option("bluray-device",disc);
            if(headers?.Count>0)Option("http-header-fields",string.Join(",",headers));
            Check(mpv_initialize(preview),"预览初始化");
        }
        private double Decode(double seconds,string outputPath,CancellationToken ct,bool fast=false,bool allowApproximate=false)
        {
            ct.ThrowIfCancellationRequested();
            // Fast preview often already lands on the requested frame; exact refinement can reuse that JPEG.
            if(decodedPosition is {} previous&&(Math.Abs(previous-seconds)<.0005||Math.Abs(decodedRequest-seconds)<.0005&&(fast||!decodedFast&&(allowApproximate||Math.Abs(previous-seconds)<=.15)))&&decodedImage!=null&&File.Exists(decodedImage))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
                if(!string.Equals(Path.GetFullPath(decodedImage),Path.GetFullPath(outputPath),StringComparison.OrdinalIgnoreCase))File.Copy(decodedImage,outputPath,true);
                return previous;
            }
            if(preview==0)Initialize(seconds);
            Check(mpv_set_property_string(preview,"hr-seek-demuxer-offset","0"),"预览跳转");
            decodedPosition=null;decodedImage=null;
            Check(mpv_set_property_string(preview,"hr-seek",fast?"no":"yes"),"预览精度");
            // Changing skipframe rebuilds the decoder between fast and exact requests.
            // Paused keyframe seeks already stop at the first available frame; retain one decoder configuration.
            foreach(var file in Directory.EnumerateFiles(temporary,"*.jpg"))File.Delete(file);
            while(Marshal.PtrToStructure<MpvEvent>(mpv_wait_event(preview,0)).Id!=0){}
            if(!loaded){Check(mpv_set_property_string(preview,"start",seconds.ToString(CultureInfo.InvariantCulture)),"预览开始位置");Command("loadfile",BluRayMedia.PlaybackPath(item.Path),"replace");}
            else Command("seek",seconds.ToString(CultureInfo.InvariantCulture),fast?"absolute+keyframes":"absolute+exact");
            var timer=Stopwatch.StartNew();var retriedExact=false;
            while(timer.Elapsed<TimeSpan.FromSeconds(10))
            {
                ct.ThrowIfCancellationRequested();var message=Marshal.PtrToStructure<MpvEvent>(mpv_wait_event(preview,.01));
                if(message.Id==7&&message.Data!=0&&Marshal.PtrToStructure<EndFile>(message.Data) is {Reason:4} end)throw new IOException("无法解码预览："+NativeError(end.Error));
                if(message.Id==8)loaded=true;
                // Check the output only once the writer has completed, instead of scanning every 10 ms.
                if(message.Id!=21)continue;
                var image=Directory.EnumerateFiles(temporary,"*.jpg").LastOrDefault();
                if(image==null||new FileInfo(image).Length<100)continue;
                var time=mpv_get_property_string(preview,"time-pos");
                var actual=seconds;
                try
                {
                    if(time!=0&&double.TryParse(Marshal.PtrToStringUTF8(time),NumberStyles.Float,CultureInfo.InvariantCulture,out var position))
                    {
                        actual=position;
                        if(!fast&&!allowApproximate&&Math.Abs(actual-seconds)>.15)
                        {
                            // Some containers overshoot an initial --start. A paused
                            // decoder will never produce another restart without a seek.
                            if(retriedExact)throw new IOException($"当前位置没有可用预览帧（请求 {seconds:F3}，实际 {actual:F3}）。");
                            Check(mpv_set_property_string(preview,"hr-seek-demuxer-offset","5"),"预览跳转重试");
                            retriedExact=true;Command("seek",seconds.ToString(CultureInfo.InvariantCulture),"absolute+exact");continue;
                        }
                    }
                }
                finally{if(time!=0)mpv_free(time);}
                // A damaged stream can have a real timestamp gap. Hover previews
                // use the first decodable frame and expose its actual timestamp,
                // without restarting the decoder or retrying an absent frame.
                ct.ThrowIfCancellationRequested();Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);File.Move(image,outputPath,true);decodedPosition=actual;decodedImage=outputPath;decodedRequest=seconds;decodedFast=fast;DecodedFrames++;return actual;
            }
            throw new TimeoutException("预览解码超时。");
        }
        public async ValueTask DisposeAsync()
        {
            await gate.WaitAsync();
            try
            {
                if(disposed)return;disposed=true;
                if(preview!=0){await Task.Run(()=>mpv_terminate_destroy(preview));preview=0;}
                if(Directory.Exists(temporary)){foreach(var file in Directory.EnumerateFiles(temporary))try{File.Delete(file);}catch(IOException){}try{Directory.Delete(temporary);}catch(IOException){}}
            }
            finally{gate.Release();}
        }
    }
}
