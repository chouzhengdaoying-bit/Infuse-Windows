using Luma.Core;
using Luma.Infrastructure;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

internal static class PlaybackCancellationCheck
{
    internal static async Task RunAsync(string path,string output)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();window.Resize(1280,720);
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        var route=window.MoveToGpu(adapter);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var options=new PlaybackOptions(RenderBackend.D3D11,Volume:0,StartSeconds:120,GpuAdapter:adapter,GpuLuid:route.Luid,
            NvidiaSdk:true,UseGpuNext:true,NvidiaVfg:true,FrameMultiplier:2,VfgQuality:"low",HdrOutput:"srgb",DisplayHdrEnabled:false,
            SuperResolutionMode:VideoEnhancementMode.Disabled,RtxHdrMode:VideoEnhancementMode.Disabled);
        var item=new MediaItem{Id="cancel-fixture",Title="Cancellation fixture",Path=Path.GetFullPath(path)};
        using(var canceled=new CancellationTokenSource())
        {
            canceled.Cancel();
            try{await player.OpenAsync(item,options,canceled.Token);throw new Exception("Pre-canceled open succeeded");}
            catch(OperationCanceledException) when(canceled.IsCancellationRequested){}
        }
        // A loopback source accepts the HTTP connection but never sends a
        // header/body. This verifies cancellation during native network I/O.
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var opening=player.OpenAsync(item with{Path=$"http://127.0.0.1:{port}/waiting.mp4"},options with{StartSeconds=0},cancel.Token);
        using var connection=await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var clock=Stopwatch.StartNew();cancel.Cancel();
        try{await opening.WaitAsync(TimeSpan.FromSeconds(6));throw new Exception("Waiting source ignored cancellation");}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        var cancelMilliseconds=clock.Elapsed.TotalMilliseconds;
        if(cancelMilliseconds>4000||player.Snapshot.State!=PlaybackState.Closed)throw new Exception("Canceled renderer did not close promptly");
        connection.Close();listener.Stop();
        await player.OpenAsync(item,options);await player.PlayAsync();await Task.Delay(1600);
        if(player.Snapshot.State!=PlaybackState.Playing||player.Snapshot.Position.TotalSeconds<120.5||player.VfgGeneratedFrames<1)
            throw new Exception("Cancellation prevented subsequent real playback");
        var position=player.Snapshot.Position.TotalSeconds;var generated=player.VfgGeneratedFrames;
        var reads=MpvPlayerController.CurrentThreadPropertyReads;
        for(int i=0;i<10000;i++){_ = player.IsSeekingObserved;_ = player.MotionInterpolationActive;_ = player.MotionInterpolationStatus;}
        var statusPropertyReads=MpvPlayerController.CurrentThreadPropertyReads-reads;
        if(statusPropertyReads!=0)throw new Exception("UI status getters performed synchronous native reads");
        var audioState=await Task.Run(player.ReadAudioDeviceState);
        using(var devices=JsonDocument.Parse(audioState.DevicesJson))
        {
            if(devices.RootElement.ValueKind!=JsonValueKind.Array||!devices.RootElement.EnumerateArray().Any(device=>
                device.TryGetProperty("name",out var name)&&name.GetString()==audioState.SelectedDevice))
                throw new Exception("Coherent audio device snapshot omitted the selected endpoint");
        }
        await Task.WhenAll(new[]{.13,.29,.07,.41}.Select(player.SetVolumeAsync));
        if(Math.Abs(double.Parse(player.Read("volume")!,System.Globalization.CultureInfo.InvariantCulture)-41)>.001)
            throw new Exception("Queued volume changes lost caller order");
        try{await player.SetAsync("winfuse-invalid-test-property","1");throw new Exception("Invalid property succeeded");}
        catch(InvalidOperationException){}
        await player.SetVolumeAsync(0);
        if(Math.Abs(double.Parse(player.Read("volume")!,System.Globalization.CultureInfo.InvariantCulture))>.001)throw new Exception("Failed property poisoned subsequent operations");
        await Task.WhenAll(player.CloseAsync(),player.CloseAsync(),player.CloseAsync());
        var report=new{preCanceled=true,waitingHttpCanceled=true,cancelMilliseconds,reopened=true,position,generated,statusPropertyReads,audioSnapshotSelectedPresent=true,orderedMutations=true,failedMutationRecovered=true,
            scope="Native blocked-loopback network cancellation and subsequent local VFG playback; not a WinUI click timing"};
        await File.WriteAllTextAsync(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS blocked network cancellation, reopen and concurrent close");
    }
}
