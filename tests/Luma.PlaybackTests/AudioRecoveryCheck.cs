using Luma.Core;
using Luma.Infrastructure;
using System.Globalization;
using System.Text.Json;

internal static class AudioRecoveryCheck
{
    public static async Task RunAsync(string path,string report)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var window=new PlaybackTestWindow.MessageWindow();
        var adapter=(await new Luma.App.WindowsNvidiaCapabilityDetector().DetectAsync()).Adapters.First(x=>x.IsNvidia).Name;
        var results=new List<object>();
        foreach(var passthrough in new[]{false,true})
        {
            await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
            await player.OpenAsync(new(){Id="audio-recovery",Title="Audio recovery",Path=Path.GetFullPath(path),OriginalLanguage="en"},new(RenderBackend.D3D11,GpuAdapter:adapter,Volume:0,StartSeconds:260,AudioLanguage:"en",Passthrough:passthrough));
            await player.PlayAsync();await Task.Delay(1000);
            double Pts()=>double.TryParse(player.Read("audio-pts"),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:double.NaN;
            var start=Pts();await Task.Delay(2500);var end=Pts();
            if(!double.IsFinite(start)||!double.IsFinite(end)||end-start<2||player.ActiveError!=null||player.Read("current-ao")!="wasapi")throw new Exception("Audio did not recover to a progressing WASAPI output: "+player.ActiveError);
            results.Add(new{passthroughRequested=passthrough,player.PassthroughFallback,start,end,historicalError=player.LastError,activeError=player.ActiveError,output=player.Read("current-ao")});
        }
        await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{version="0.6.13",results,scope="Real Blu-ray main playlist, NVIDIA D3D11, PCM and passthrough recovery; audio output clock verified, not an audible quality assessment."},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS Blu-ray audio recovery: progressing WASAPI output with no active decode error in PCM and passthrough modes.");
    }
}
