using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunPresentationClockQaAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "presentation-clock-qa.json");
        try
        {
            preferences.Choices["插帧"] = "NVIDIA VFG";
            preferences.Choices["插帧倍数"] = "3×";
            preferences.Choices["插帧质量"] = "高";
            preferences.Choices["RTX Video Super Resolution"] = "自动";
            preferences.Choices["RTX Video HDR"] = "自动";
            preferences.Choices["播放速度"] = "正常";
            preferences.Choices["连续播放"] = "关闭";
            preferences.Choices["volume"] = "0";
            preferences.Toggles["循环播放"] = false;
            var source = Environment.GetCommandLineArgs().Skip(1).First(File.Exists);
            await OpenLocalFileAsync(source);
            await Task.Delay(1700, lifetime.Token);
            var start = Engine.PlaybackRestarts;
            await Engine.SeekAsync(TimeSpan.FromSeconds(120));
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while ((Engine.PlaybackRestarts == start || Engine.IsSeeking) && wait.Elapsed.TotalSeconds < 6)
                await Task.Delay(15, lifetime.Token);
            var runtime = HdrSceneState();
            var engine = Engine;
            await Task.Run(() => PresentationClockAudit.RunAsync(engine, path, runtime, lifetime.Token), lifetime.Token);
            await ClosePlayerAsync();
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = false, error = ex.ToString() }));
        }
    }
}
