using Luma.Core;
using Luma.Infrastructure;
using System.Text.Json;
internal static class AudioDeviceFallbackCheck
{
    internal static async Task RunAsync(string source,string output)
    {
        using var window=new PlaybackTestWindow.MessageWindow(true);
        await using var player=new MpvPlayerController();player.AttachWindow(window.Handle);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        await player.OpenAsync(new MediaItem{Id="audio-fallback",Title="Audio fallback",Path=source},new(RenderBackend.D3D11,Volume:0,AudioDevice:"wasapi/{00000000-0000-0000-0000-000000000000}")).WaitAsync(TimeSpan.FromSeconds(20));
        var selected=player.ReadAudioDeviceState().SelectedDevice;
        if(selected!="auto")throw new Exception("A missing saved audio endpoint did not fall back to the system default");
        await player.CloseAsync();
        await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=true,selected,elapsedMilliseconds=clock.Elapsed.TotalMilliseconds,runtime=PlaybackRuntimeIdentity.Read()},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS missing audio endpoint falls back to the system default before playback");
    }
}
