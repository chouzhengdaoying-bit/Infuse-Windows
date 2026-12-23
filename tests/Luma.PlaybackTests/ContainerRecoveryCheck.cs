using Luma.App;
using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;

internal static class ContainerRecoveryCheck
{
    public static async Task RunAsync(string directory,string report)
    {
        using var host=new NativeVideoHost(0);host.Resize(0,0,640,360);host.Show(false);
        await using var player=new MpvPlayerController();player.AttachWindow(host.Handle);
        var item=new MediaItem{Id="container-recovery",Title="Recovery fixture",Path=Path.Combine(directory,"resync-recoverable-0620.mkv")};
        await player.OpenAsync(item,new(RenderBackend.D3D11,Composition:true,Volume:0));await player.PlayAsync();
        for(var i=0;i<100&&player.RecoveryNotice==null;i++)await Task.Delay(50);
        if(player.RecoveryNotice==null||player.LastError==null||player.ActiveError!=null)throw new Exception("Native MKV resynchronization was not recognized, or its original diagnostic was lost: "+player.LastError);
        var before=player.Snapshot.Position;await Task.Delay(500);
        if(player.Snapshot.Position<=before||player.Snapshot.State!=PlaybackState.Playing)throw new Exception("Playback did not advance after MKV resynchronization");
        var recoveredDiagnostic=player.LastError;await player.CloseAsync();
        await player.OpenAsync(item with{Path=Path.Combine(directory,"resync-unrecoverable-0620.mkv")},new(RenderBackend.D3D11,Composition:true,Volume:0));await player.PlayAsync();
        for(var i=0;i<100&&player.ActiveError==null;i++)await Task.Delay(50);
        if(player.ActiveError==null||player.RecoveryNotice!=null)throw new Exception("Unrecovered MKV read failure was hidden");
        var unrecoveredDiagnostic=player.ActiveError;await player.CloseAsync();
        try{await player.OpenAsync(item with{Path=Path.Combine(directory,"nonexistent-0620.mkv")},new(RenderBackend.D3D11,Composition:true,Volume:0));throw new Exception("Missing media was accepted");}
        catch(IOException){}
        if(string.IsNullOrEmpty(player.ActiveError))throw new Exception("Fatal open failure was hidden");
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.20",nativeRecoveredPlaybackAdvances=true,originalDiagnosticRetained=true,recoveredDiagnostic,unrecoveredDiagnostic,unrecoveredFailureVisible=true,fatalOpenFailureVisible=true},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS native MKV recovery, continued playback, retained diagnostic, unrecovered read error and fatal open failure");
    }
}
