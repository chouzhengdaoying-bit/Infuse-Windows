using Luma.Infrastructure;

namespace Luma.App;

public sealed partial class MainWindow
{
    private static Microsoft.UI.Windowing.DisplayArea[] PhysicalDisplayAreas()
    {
        var outputs=WindowsDisplayAdapter.FindAll();
        var areas=Microsoft.UI.Windowing.DisplayArea.FindAll();
        // FindAll exposes indexed access without a WinRT IEnumerable on some builds.
        return Enumerable.Range(0,areas.Count).Select(i=>areas[i]).Where(area=>
            WindowsDisplayAdapter.DisplayAt(area.WorkArea.X+8,area.WorkArea.Y+8) is {} name&&
            outputs.Any(x=>x.Display==name)).ToArray();
    }
    private async Task SelectQaDisplayAsync()
    {
        if(!StartupTrace.LocalQa)throw new InvalidOperationException("Display selection is restricted to local QA");
        var vendor=Environment.GetEnvironmentVariable("WINFUSE_QA_OTHER_DISPLAY")=="1"?0x1002u:0x10deu;
        var window=WinRT.Interop.WindowNative.GetWindowHandle(this);
        if(WindowsDisplayAdapter.ForWindow(window)?.Vendor==vendor)return;
        var areas=PhysicalDisplayAreas();
        for(var index=0;index<areas.Length;index++)
        {
            var area=areas[index];AppWindow.Move(new(area.WorkArea.X+40,area.WorkArea.Y+40));await Task.Delay(600,lifetime.Token);
            if(WindowsDisplayAdapter.ForWindow(window)?.Vendor==vendor){ConnectedPlaybackAdapter(true);return;}
        }
        throw new InvalidOperationException("Requested physical display GPU is unavailable");
    }
}
