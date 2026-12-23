using Luma.Infrastructure;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task SelectQaDisplayAsync()
    {
        if(!StartupTrace.LocalQa)throw new InvalidOperationException("Display selection is restricted to local QA");
        var vendor=Environment.GetEnvironmentVariable("WINFUSE_QA_OTHER_DISPLAY")=="1"?0x1002u:0x10deu;
        var window=WinRT.Interop.WindowNative.GetWindowHandle(this);
        if(WindowsDisplayAdapter.ForWindow(window)?.Vendor==vendor)return;
        var areas=Microsoft.UI.Windowing.DisplayArea.FindAll();
        for(var index=0;index<areas.Count;index++)
        {
            var area=areas[index];AppWindow.Move(new(area.WorkArea.X+40,area.WorkArea.Y+40));await Task.Delay(600,lifetime.Token);
            if(WindowsDisplayAdapter.ForWindow(window)?.Vendor==vendor){ConnectedPlaybackAdapter(true);return;}
        }
        throw new InvalidOperationException("Requested physical display GPU is unavailable");
    }
}
