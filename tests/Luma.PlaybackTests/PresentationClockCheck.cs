using Luma.App;
using Luma.Core;
using Luma.Infrastructure;

internal static class PresentationClockCheck
{
    internal static async Task RunAsync(string path, string report)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var window = new PlaybackTestWindow.MessageWindow(true);
        var gpu = WindowsDisplayAdapter.ForWindow(window.Handle);
        if (gpu?.Vendor != 0x10de) throw new InvalidOperationException("Requires an NVIDIA-connected display");
        await using var player = new MpvPlayerController();
        player.AttachWindow(window.Handle);
        var options = new PlaybackOptions(RenderBackend.D3D11, GpuAdapter:gpu.Name, NvidiaSdk:true, NvidiaVfg:true,
            FrameMultiplier:3, VfgQuality:"high", Volume:0, StartSeconds:120, HdrOutput:"pq", DisplayHdrEnabled:true,
            UseGpuNext:true, OutputWidth:3840, OutputHeight:2160,
            SuperResolutionMode:VideoEnhancementMode.Automatic, RtxHdrMode:VideoEnhancementMode.Automatic,
            Presentation:new("audio",1), AudioDevice:Environment.GetEnvironmentVariable("WINFUSE_QA_RESOURCE_AUDIO_DEVICE") ?? "auto");
        await player.OpenAsync(new MediaItem { Id="clock", Title="Clock", Path=Path.GetFullPath(path) }, options);
        await player.PlayAsync();
        await PresentationClockAudit.RunAsync(player, report, PlaybackRuntimeIdentity.Read());
        using var result = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(report));
        if (!result.RootElement.GetProperty("passed").GetBoolean())
            throw new InvalidOperationException(result.RootElement.GetProperty("failures").GetRawText());
    }
}
