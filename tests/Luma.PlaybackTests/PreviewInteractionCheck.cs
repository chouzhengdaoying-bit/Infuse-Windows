using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Text.Json;

internal static class PreviewInteractionCheck
{
    public static async Task RunAsync(string path,string report)
    {
        var item=new MediaItem{Id="preview-interaction",Title="Preview interaction",Path=Path.GetFullPath(path),OriginalLanguage="en"};
        item=item with{Technical=await new MediaInfoProbe(Path.Combine(AppContext.BaseDirectory,"NativeTools","MediaInfo","MediaInfo.exe")).ProbeAsync(item.Path,default)};
        var directory=Path.Combine(Path.GetTempPath(),"Winfuse-preview-interaction-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        var results=new List<object>();
        try
        {
            foreach(var preparation in new[]{"cold","opening","details"})
            {
                using var host=new NativeVideoHost(0);host.Resize(0,0,1280,720);host.Show(false);
                await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
                await using var preview=MpvPlayerController.CreateThumbnailSession(item);
                var preparationClock=Stopwatch.StartNew();
                if(preparation=="details")await preview.PrepareAsync(120);
                preparationClock.Stop();
                var open=Stopwatch.StartNew();
                var prepare=preparation=="opening"?preview.PrepareAsync(120):Task.CompletedTask;
                await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0,StartSeconds:120,GpuAdapter:"AMD Radeon(TM) 890M Graphics",MotionInterpolationMode:VideoEnhancementMode.Automatic));
                await player.PlayAsync();open.Stop();
                var hover=Stopwatch.StartNew();var actual=await preview.CreateFastAsync(600,Path.Combine(directory,"fast.jpg"));hover.Stop();await prepare;
                if(player.Snapshot.State!=PlaybackState.Playing||player.Snapshot.Position.TotalSeconds>125||Math.Abs(actual-600)>10)throw new Exception("Opening preview changed main playback or decoded an unrelated frame.");
                await player.PauseAsync();await Task.Delay(150);var position=player.Snapshot.Position;var mixed=new List<object>();
                foreach(var target in new[]{300,600,900})
                {
                    var clock=Stopwatch.StartNew();var frame=await preview.CreateFastAsync(target,Path.Combine(directory,"fast.jpg"));clock.Stop();var fast=clock.Elapsed.TotalMilliseconds;
                    clock.Restart();await preview.CreateAsync(target,Path.Combine(directory,"exact.jpg"));clock.Stop();
                    var bytes=await File.ReadAllBytesAsync(Path.Combine(directory,"exact.jpg"));
                    if(bytes.Length<1000||bytes[0]!=255||bytes[1]!=216)throw new Exception("Preview image is not a valid JPEG.");
                    mixed.Add(new{target,frame,fastMilliseconds=fast,exactMilliseconds=clock.Elapsed.TotalMilliseconds});
                }
                if(preview.DecoderCreations!=1||player.Snapshot.State!=PlaybackState.Paused||Math.Abs((player.Snapshot.Position-position).TotalSeconds)>.1)throw new Exception("Mixed requests recreated the decoder or altered main playback.");
                var beforeIdle=preview.DecodedFrames;using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;await Task.Delay(1000);
                if(preview.DecodedFrames!=beforeIdle)throw new Exception("Paused preview decoder continued decoding while idle");
                results.Add(new{preparation,preparationMilliseconds=preparationClock.Elapsed.TotalMilliseconds,openingMilliseconds=open.Elapsed.TotalMilliseconds,firstHoverMilliseconds=hover.Elapsed.TotalMilliseconds,mixed,decoderCreations=preview.DecoderCreations,idleDecodedFrames=preview.DecodedFrames-beforeIdle,idleProcessCpuMilliseconds=(process.TotalProcessorTime-cpu).TotalMilliseconds});
            }
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.8",results,scope="Native cold, concurrent opening, and prior detail-page preparation; excludes WinUI image rendering and pointer dispatch."},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine("PASS preview preparation alongside opening, mixed fast/exact images, one decoder, unchanged main playback.");
        }
        finally{foreach(var file in Directory.EnumerateFiles(directory))File.Delete(file);Directory.Delete(directory);}
    }
}
