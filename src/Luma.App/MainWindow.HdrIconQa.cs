using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task<object> CheckHdrIconsQaAsync(FrameworkElement root)
    {
        using var renderer=new HdrUiTreeRenderer(UiCanvasDevice.Current,(float)displayColor.ReferenceWhiteNits);
        var results=new List<object>();
        var icons=GlassDescendants(root).OfType<Viewbox>().Where(x=>GlassDescendants(x).OfType<Microsoft.UI.Xaml.Shapes.Path>().Any()).ToArray();
        foreach(var icon in icons)
        {
            var visible=true;
            for(DependencyObject? node=icon;node!=null;node=VisualTreeHelper.GetParent(node))
            {if(node is UIElement element&&(element.Visibility!=Visibility.Visible||element.Opacity<.01)){visible=false;break;}if(ReferenceEquals(node,root))break;}
            if(!visible||!icon.IsLoaded||icon.ActualWidth<1||icon.ActualHeight<1)continue;
            var bounds=icon.TransformToVisual(root).TransformBounds(new(0,0,icon.ActualWidth,icon.ActualHeight));
            if(bounds.Right<0||bounds.Bottom<0||bounds.Left>=root.ActualWidth||bounds.Top>=root.ActualHeight)continue;
            var dpi=(float)(96*(root.XamlRoot?.RasterizationScale??1));
            using var target=new CanvasRenderTarget(UiCanvasDevice.Current,(float)icon.ActualWidth,(float)icon.ActualHeight,dpi,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
            var reference=new RenderTargetBitmap();await reference.RenderAsync(icon,(int)target.SizeInPixels.Width,(int)target.SizeInPixels.Height);
            var expected=(await reference.GetPixelsAsync()).ToArray();
            renderer.Render(target,icon);var actual=target.GetPixelBytes();
            var expectedAlpha=0d;var actualAlpha=0d;
            for(var pixel=0;pixel<expected.Length/4;pixel++)expectedAlpha+=expected[pixel*4+3]/255d;
            for(var pixel=0;pixel<actual.Length/8;pixel++)actualAlpha+=(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(actual,pixel*8+6));
            if(expectedAlpha<2)continue;
            // RenderTargetBitmap's requested size is scaled again by XAML's
            // rasterization scale. Compare coverage density, not the raw sum
            // across two different physical pixel counts.
            var ratio=(actualAlpha/(actual.Length/8d))/(expectedAlpha/(expected.Length/4d));
            if(renderer.Primitives==0||!double.IsFinite(ratio)||ratio<.65||ratio>1.5)
                throw new InvalidOperationException($"HDR glyph differs from the independently rendered XAML icon: {icon.ActualWidth}x{icon.ActualHeight}, alpha={actualAlpha:F2}/{expectedAlpha:F2}, ratio={ratio:F3}");
            results.Add(new{width=icon.ActualWidth,height=icon.ActualHeight,referenceWidth=reference.PixelWidth,referenceHeight=reference.PixelHeight,nativeWidth=target.SizeInPixels.Width,nativeHeight=target.SizeInPixels.Height,referenceAlpha=expectedAlpha,hdrAlpha=actualAlpha,ratio,primitives=renderer.Primitives});
        }
        if(results.Count==0)throw new InvalidOperationException("No visible icons were independently verified in this scene");
        return new{icons=results.Count,results};
    }

    private async Task RunHdrWholeAppQaAsync()
    {
        var stages=new List<object>();var report=Path.Combine(AppContext.BaseDirectory,"hdr-whole-app-qa.json");
        var appearance=preferences.Choices.GetValueOrDefault("外观");
        try
        {
            await SelectQaDisplayAsync();
            foreach(var theme in new[]{"浅色","深色"})
            {
                preferences.Choices["外观"]=theme;ApplyTheme();glassNavigation?.RefreshMaterial(Orange);InvalidateNavigationPages();
                await RunPageAuditQaAsync();
                var path=Path.Combine(AppContext.BaseDirectory,"page-audit-qa.json");
                var content=await File.ReadAllTextAsync(path);using var pageReport=JsonDocument.Parse(content);
                await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,theme=="浅色"?"hdr-pages-light-qa.json":"hdr-pages-dark-qa.json"),content);
                if(!pageReport.RootElement.GetProperty("passed").GetBoolean())throw new InvalidOperationException("HDR page audit failed: "+content);
                if(hdrScene==null||hdrSceneFrames<20)throw new InvalidOperationException("HDR scene stopped during the page audit");
                stages.Add(new{theme,pages=pageReport.RootElement.GetProperty("report").GetArrayLength()});
                await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,inProgress=true,stages}));
            }
            await RunInteractionQaAsync();
            var interaction=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"interaction-qa.json"));
            using var interactionReport=JsonDocument.Parse(interaction);
            if(!interactionReport.RootElement.GetProperty("passed").GetBoolean())throw new InvalidOperationException("HDR interaction audit failed: "+interaction);
            if(hdrScene==null)throw new InvalidOperationException("HDR scene stopped during the interaction audit");
            stages.Add(new{interaction=true});
            await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=true,stages},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(report,JsonSerializer.Serialize(new{passed=false,stages,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{if(appearance==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=appearance;ApplyTheme();}
    }
}
