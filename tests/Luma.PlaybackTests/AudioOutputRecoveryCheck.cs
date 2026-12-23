using Luma.Core;
using Luma.Infrastructure;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

internal static class AudioOutputRecoveryCheck
{
    public static async Task RunAsync(string path,string report)
    {
        var results=new List<object>();
        using var window=new PlaybackTestWindow.MessageWindow();
        var outputs=WindowsDisplayAdapter.FindAll().DistinctBy(x=>x.Name).ToArray();
        foreach(var output in outputs)
        foreach(var passthrough in new[]{false,true})
        {
            window.MoveToGpu(output.Name);
            await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
            await player.OpenAsync(new(){Id="audio-output-recovery",Title="Audio output recovery",Path=Path.GetFullPath(path)},
                new(RenderBackend.D3D11,GpuAdapter:output.Name,Volume:0,StartSeconds:30,Passthrough:passthrough));
            double Pts()=>double.TryParse(player.Read("audio-pts"),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:double.NaN;
            void Error(string prefix)
            {
                var type=typeof(MpvPlayerController);var gate=type.GetField("gate",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(player)!;
                lock(gate)type.GetMethod("RecordPlaybackError",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(player,[prefix,"Failed to initialize audio driver 'wasapi'"]);
            }
            await player.PauseAsync();await Task.Delay(350);Error("ao");await Task.Delay(700);
            if(player.ActiveError==null)throw new Exception("Paused playback falsely cleared an audio initialization failure");
            await player.PlayAsync();await Task.Delay(700);var start=Pts();await Task.Delay(1400);var end=Pts();
            if(!double.IsFinite(start)||end-start<1||player.ActiveError!=null||player.LastError==null||player.Read("current-ao")!="wasapi")
                throw new Exception("Actual WASAPI clock did not establish recovery: "+player.ActiveError);
            var recoveredHistory=player.LastError;
            await player.PauseAsync();await player.SetAsync("aid","no");await Task.Delay(350);Error("ao");
            await player.PlayAsync();await Task.Delay(1200);
            if(player.ActiveError==null)throw new Exception("Video-only progress falsely cleared an audio failure");
            await player.SetAsync("aid","auto");await Task.Delay(1600);
            if(player.ActiveError!=null||!double.IsFinite(Pts()))throw new Exception("Restoring a real audio output failed to recover");
            Error("demux");await Task.Delay(1000);
            if(player.ActiveError==null)throw new Exception("An unrelated source error was incorrectly cleared by audio progress");
            results.Add(new{display=output.Display,gpu=output.Name,passthrough,actualGpu=player.GpuAdapter,player.GpuAdapterVerified,
                start,end,recoveredHistory,pendingWithoutAudio=true,unrelatedErrorPreserved=true,
                scope="Real native playback and audio clock. A controlled mpv log callback injects initialization failures; not a physical cable failure or audible quality test."});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,results},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"PASS audio-output recovery on {outputs.Length} connected GPUs, PCM and passthrough; paused/no-audio/unrelated-error guards.");
    }
}
