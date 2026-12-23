using Luma.Core;
using Microsoft.UI.Windowing;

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
        var target=ConnectedPlaybackAdapter(true);
        if(target==null||Engine.UsesAdapter(target))return;
        var targetArea=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
        StartupTrace.Mark("player-display-gpu-switching",new{from=Engine.GpuAdapter,to=target.Name,luid=target.Luid,position=before.Position.TotalSeconds,speed=before.Speed,state=before.State.ToString()});
        switchingPlayerGpu=true;
        try
        {
            await OpenPlayerAsync(item,before.Position.TotalSeconds,before.Speed,before.State!=PlaybackState.Playing,tracks.audio,tracks.external==null?tracks.subtitle:"no",tracks.external,tracks.title,tracks.language,targetArea,before.Volume,tracks.device);
            if(playerOverlay==null)return;
            // A final move after the first frame was attached still needs
            // a queued update. An earlier one was handled inside the open.
            var current=ConnectedPlaybackAdapter(true);
            if(target.Luid!=current?.Luid&&!Engine.UsesAdapter(current)){QueueDisplayHdrStateUpdate();return;}
            if(!Engine.UsesAdapter(current))throw new InvalidOperationException("Playback did not bind to the display's GPU");
            var restored=await Engine.CaptureResumeStateAsync();
            StartupTrace.Mark("player-display-gpu-switched",new{adapter=Engine.GpuAdapter,luid=Engine.GpuLuid,verified=Engine.GpuAdapterVerified,position=restored.Position.TotalSeconds,speed=restored.Speed,paused=restored.State==PlaybackState.Paused,nvidia=Engine.NvidiaSdkRequested,vfg=Engine.NvidiaVfgRequested});
        }
        finally{switchingPlayerGpu=false;if(playerOverlay==null)ReleaseSourcePlayback();}
    }
}
