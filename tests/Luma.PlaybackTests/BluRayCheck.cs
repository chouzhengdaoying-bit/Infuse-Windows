using System.Text.Json;
using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class BluRayCheck
{
    // Give this test a folder with the same short, non-encrypted fixture
    // authored both as a BDMV tree and as a UDF Blu-ray image.
    internal static async Task RunAsync(string folder,string report)
    {
        var source=new MediaSource("disc-test","Discs",SourceKind.Local,Path.GetFullPath(folder));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct=timeout.Token;
        var scan=await new LocalMediaScanner().ScanAsync(source,null,ct);
        var image=scan.Items.Single(x=>BluRayMedia.IsImage(x.Path));
        var disc=scan.Items.Single(x=>scan.DiscIds.Contains(x.Id));
        var probe=new MediaInfoProbe(Path.Combine(AppContext.BaseDirectory,"NativeTools","MediaInfo","MediaInfo.exe"));
        var results=new List<object>();
        var errors=new List<string>();
        var adapter=(await new WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        using var window=new PlaybackTestWindow.MessageWindow();
        window.MoveToGpu(adapter);
        var outputs=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"disc-"+Guid.NewGuid().ToString("N"));
        await using var artwork=new LocalVideoArtworkCache(outputs);
        Directory.CreateDirectory(outputs);
        foreach(var file in new[]{disc,image})
        {
            var isImage=BluRayMedia.IsImage(file.Path);
            var info=await probe.ProbeAsync(file.Path,ct);
            if(info is not {Width:>0,Height:>0,DurationSeconds:>12 and <600}||info.Audio.Count==0)
                throw new InvalidDataException($"Incorrect track info ({isImage}): {JsonSerializer.Serialize(info)}");
            var item=file with{Technical=info,DurationSeconds=info.DurationSeconds};
            var poster=await artwork.ResolveAsync(item,ct);
            if(poster==null||new FileInfo(poster).Length<800)errors.Add($"Missing artwork ({isImage})");
            var jpg=Path.Combine(outputs,isImage?"image.jpg":"disc.jpg");
            await using(var preview=MpvPlayerController.CreateThumbnailSession(item))
            {
                var pts=await preview.CreateBestAvailableAsync(7.2,jpg,ct);
                if(Math.Abs(pts-7.2)>.55||new FileInfo(jpg).Length<500)errors.Add($"Preview failure ({isImage}): {pts}");
            }
            await using var player=new MpvPlayerController();
            player.AttachWindow(window.Handle);
            await player.OpenAsync(item,new PlaybackOptions(RenderBackend.D3D11,GpuAdapter:adapter,Volume:0,
                AudioDevice:Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE")??"auto"),ct);
            await player.PlayAsync();
            await Task.Delay(1250,ct);
            var initial=player.Snapshot;
            if(initial.State!=PlaybackState.Playing||initial.Position.TotalSeconds<.5||
                Math.Abs(initial.Duration.TotalSeconds-info.DurationSeconds)>1)errors.Add($"Title playback failed ({isImage})");
            await player.SeekAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(1050,ct);
            var after=player.Snapshot;
            if(after.Position.TotalSeconds<9.9||after.Position.TotalSeconds>13)errors.Add($"Title seek failed ({isImage})");
            results.Add(new{isImage,info.Width,info.Height,info.VideoCodec,info.DurationSeconds,initial,after,posterBytes=poster==null?0:new FileInfo(poster).Length});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=errors.Count==0,failures=errors,results}),ct);
        if(errors.Count!=0)throw new InvalidDataException(string.Join(", ",errors));
    }
}
