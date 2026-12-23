using Microsoft.Graphics.Display;

namespace Luma.App;

public sealed partial class MainWindow
{
    private HdrDisplayProfile displayColor = HdrDisplayProfile.Unknown();
    private ulong displayColorId;
    private event Action<HdrDisplayProfile>? DisplayColorChanged;

    private HdrDisplayProfile ReadDisplayColor()
    {
        var device = AnimationHardwareState.DisplayDevice(WinRT.Interop.WindowNative.GetWindowHandle(this));
        HdrDisplayProfile next;
        try
        {
            var area=Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            if (displayInfo == null || displayColorId != area.DisplayId.Value)
            {
                // A window-bound object's color snapshot can lag behind its
                // HWND's monitor during a move. Bind to the actual target ID,
                // so a new monitor is never paired with the old one's values.
                ReleaseDisplayInformation();
                displayInfo = DisplayInformation.CreateForDisplayId(area.DisplayId);
                displayColorId = area.DisplayId.Value;
                displayInfo.AdvancedColorInfoChanged += OnDisplayAdvancedColorChanged;
                displayInfo.ColorProfileChanged += OnDisplayAdvancedColorChanged;
            }
            next = SnapshotDisplayColor(displayInfo.GetAdvancedColorInfo(),device);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            next = HdrDisplayProfile.Unknown(device);
        }
        displayInfoDevice = device;
        if (next != displayColor)
        {
            displayColor = next;
            StartupTrace.Mark("display-color-profile", next);
            DisplayColorChanged?.Invoke(next);
        }
        return next;
    }

    private static HdrDisplayProfile SnapshotDisplayColor(DisplayAdvancedColorInfo info,string device) =>
            new(device, true, info.CurrentAdvancedColorKind.ToString(),
                info.IsAdvancedColorKindAvailable(DisplayAdvancedColorKind.HighDynamicRange),
                HdrDisplayProfile.Positive(info.MaxLuminanceInNits),
                HdrDisplayProfile.Positive(info.MaxAverageFullFrameLuminanceInNits),
                HdrDisplayProfile.Black(info.MinLuminanceInNits),
                HdrDisplayProfile.Positive(info.SdrWhiteLevelInNits),
                HdrChromaticity.From(info.RedPrimary.X, info.RedPrimary.Y),
                HdrChromaticity.From(info.GreenPrimary.X, info.GreenPrimary.Y),
                HdrChromaticity.From(info.BluePrimary.X, info.BluePrimary.Y),
                HdrChromaticity.From(info.WhitePoint.X, info.WhitePoint.Y));

    private async Task RunDisplayColorQaAsync()
    {
        var report=Path.Combine(AppContext.BaseDirectory,"display-color-qa.json");
        var originalPosition=AppWindow.Position;var originalSize=AppWindow.Size;
        var events=new List<HdrDisplayProfile>();
        void Changed(HdrDisplayProfile value)=>events.Add(value);
        DisplayColorChanged+=Changed;
        try
        {
            var areas=Microsoft.UI.Windowing.DisplayArea.FindAll();var readings=new List<object>();
            for(var i=0;i<areas.Count;i++)
            {
                var area=areas[i];
                using var info=DisplayInformation.CreateForDisplayId(area.DisplayId);
                var profile=SnapshotDisplayColor(info.GetAdvancedColorInfo(),"display-id:"+area.DisplayId.Value);
                var bounds=area.WorkArea;
                AppWindow.MoveAndResize(new(bounds.X+12,bounds.Y+12,Math.Min(originalSize.Width,bounds.Width-24),Math.Min(originalSize.Height,bounds.Height-24)));
                await Task.Delay(1100,lifetime.Token);
                var current=ReadDisplayColor();
                if(!current.Available||current.ColorKind!=profile.ColorKind||current.SystemWhiteNits!=profile.SystemWhiteNits||current.PeakNits!=profile.PeakNits)
                    throw new InvalidOperationException("Window-bound display parameters did not follow the destination monitor");
                readings.Add(new{index=i+1,profile,windowProfile=current});
            }
            await File.WriteAllTextAsync(report,System.Text.Json.JsonSerializer.Serialize(new{passed=true,pid=Environment.ProcessId,readings,changeEvents=events},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,System.Text.Json.JsonSerializer.Serialize(new{passed=false,error=ex.ToString()}));}
        finally
        {
            DisplayColorChanged-=Changed;
            if(!shutdownRunning){AppWindow.MoveAndResize(new(originalPosition.X,originalPosition.Y,originalSize.Width,originalSize.Height));ReadDisplayColor();}
        }
    }

    private void ReleaseDisplayColor()
    {
        ReleaseDisplayInformation();
        DisplayColorChanged = null;
    }
    private void ReleaseDisplayInformation()
    {
        if (displayInfo == null) return;
        displayInfo.AdvancedColorInfoChanged -= OnDisplayAdvancedColorChanged;
        displayInfo.ColorProfileChanged -= OnDisplayAdvancedColorChanged;
        displayInfo.Dispose();
        displayInfo = null;
        displayColorId = 0;
    }
}
