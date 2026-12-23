using Luma.Core;
using Microsoft.UI.Windowing;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task ReopenForDisplayAdapterAsync(MediaItem item)
    {
        var stage=playerOverlay;if(stage==null)return;
        // Finish a held-key speed override before preserving the user's speed.
        await CancelSeekKeyAsync();
        var tracks=await Task.Run(()=>
        {
            var audio=Engine.AudioId;var subtitle=Engine.SubtitleId;var device=Engine.AudioDevice;
            string? external=null,title=null,language=null;
            for(var i=0;i<(int)ReadPlayerNumber("track-list/count");i++)
                if(Engine.Read($"track-list/{i}/type")=="sub"&&Engine.Read($"track-list/{i}/id")==subtitle&&Engine.Read($"track-list/{i}/external-filename") is {Length:>0} path)
                {external=path;title=Engine.Read($"track-list/{i}/title");language=Engine.Read($"track-list/{i}/lang");break;}
            return (audio,subtitle,device,external,title,language);
        });
        if(!ReferenceEquals(stage,playerOverlay)||openingPlayer||closingPlayer||shutdownRunning||selected?.Id!=item.Id)return;
        var before=await Engine.CaptureResumeStateAsync();
        if(!ReferenceEquals(stage,playerOverlay)||openingPlayer||closingPlayer||shutdownRunning||selected?.Id!=item.Id)return;
        var target=ConnectedPlaybackAdapter()?.Name;
        var targetArea=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
        StartupTrace.Mark("player-display-gpu-switching",new{from=Engine.GpuAdapter,to=target,position=before.Position.TotalSeconds,speed=before.Speed,state=before.State.ToString()});
        switchingPlayerGpu=true;
        try
        {
            await OpenPlayerAsync(item,before.Position.TotalSeconds,before.Speed,before.State!=PlaybackState.Playing,tracks.audio,tracks.external==null?tracks.subtitle:"no",tracks.external,tracks.title,tracks.language,targetArea);
            if(playerOverlay==null)return;
            await Engine.SetVolumeAsync(before.Volume);
            if(tracks.device.Length>0&&tracks.device!="auto")
            {
                var devices=await Task.Run(Engine.ReadAudioDeviceState);
                using var json=JsonDocument.Parse(devices.DevicesJson);
                if(json.RootElement.EnumerateArray().Any(x=>x.TryGetProperty("name",out var name)&&name.GetString()==tracks.device))await Engine.SetAsync("audio-device",tracks.device);
            }
            if(Engine.GpuAdapter!=target||!Engine.GpuAdapterVerified)throw new InvalidOperationException("Playback did not bind to the display's GPU");
            StartupTrace.Mark("player-display-gpu-switched",new{adapter=Engine.GpuAdapter,verified=Engine.GpuAdapterVerified,position=player.Snapshot.Position.TotalSeconds,speed=player.Snapshot.Speed,paused=player.Snapshot.State==PlaybackState.Paused,nvidia=Engine.NvidiaSdkRequested,vfg=Engine.NvidiaVfgRequested});
        }
        finally{switchingPlayerGpu=false;if(playerOverlay==null)ReleaseSourcePlayback();}
    }
}
