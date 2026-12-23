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
    private async Task RunHdrInputQaAsync()
    {
        var results=new List<object>();var path=Path.Combine(AppContext.BaseDirectory,"hdr-input-qa.json");
        var old=preferences.Choices.GetValueOrDefault("外观");
        try
        {
            await SelectQaDisplayAsync();
            foreach(var theme in new[]{"浅色","深色"})
            foreach(var text in new[]{"HDR interface 123","液态玻璃 ABC 123","Movie 🎬 HDR","First line\n第二行文字"})
            {
                preferences.Choices["外观"]=theme;ApplyTheme();CloseOverlay();
                var host=new Grid{Background=UiTheme.Raw("#00000000")};overlay=host;
                var box=new TextBox{AcceptsReturn=true,Text=text,Width=500,Height=text.Contains('\n')?120:60,FontSize=20,FontFamily=UiTheme.TextFont,Foreground=UiTheme.Raw(theme=="深色"?"#FFFFFF":"#000000"),Background=UiTheme.Raw("#00000000"),BorderThickness=new(0),Padding=new(12),TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                host.Children.Add(box);shell.Children.Add(host);await Task.Delay(250,lifetime.Token);shell.UpdateLayout();
                var center=box.TransformToVisual(shell).TransformPoint(new Windows.Foundation.Point(box.ActualWidth/2,box.ActualHeight/2));
                var hit=InputSurfaceAudit.Hit(center,shell,box);
                if(!hit.Target)
                    throw new InvalidOperationException($"Input surface unavailable: {hit.Obstruction}");
                if(HdrSceneRequested&&(hdrXamlVisual?.IsVisible!=false||hdrScene==null))
                    throw new InvalidOperationException("FP16 input test lost the hidden XAML branch");
                var scale=box.XamlRoot?.RasterizationScale??1;var dpi=(float)(96*scale);
                using var renderer=new HdrUiTreeRenderer(UiCanvasDevice.Current,(float)displayColor.ReferenceWhiteNits);
                using var target=new CanvasRenderTarget(UiCanvasDevice.Current,(float)box.ActualWidth,(float)box.ActualHeight,dpi,Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float,CanvasAlphaMode.Premultiplied);
                var reference=new RenderTargetBitmap();await reference.RenderAsync(box,(int)target.SizeInPixels.Width,(int)target.SizeInPixels.Height);var expected=(await reference.GetPixelsAsync()).ToArray();
                renderer.Render(target,box);var actual=target.GetPixelBytes();
                var expectedInk=0d;var actualInk=0d;
                for(var pixel=0;pixel<expected.Length/4;pixel++)expectedInk+=expected[pixel*4+3]/255d;
                for(var pixel=0;pixel<actual.Length/8;pixel++)actualInk+=(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(actual,pixel*8+6));
                var ratio=(actualInk/(actual.Length/8d))/(expectedInk/(expected.Length/4d));
                StartupTrace.Mark("hdr-input-sample",new{theme,text,ratio,nativeFirst=box.GetRectFromCharacterIndex(0,false),box.Padding,box.FontSize,textScale=new Windows.UI.ViewManagement.UISettings().TextScaleFactor,layout=renderer.InputLayoutState});
                if(renderer.InputPaints!=1||!double.IsFinite(ratio)||ratio<.65||ratio>1.5)throw new InvalidOperationException($"HDR input differs: {theme}, ratio={ratio}, expected={expectedInk}, actual={actualInk}");
                if(!box.Focus(FocusState.Keyboard))throw new InvalidOperationException("Keyboard focus was rejected");
                box.Select(1,Math.Min(5,text.Length-1));await Task.Delay(100,lifetime.Token);renderer.Render(target,box);
                if(renderer.SelectionPaints!=1||box.FocusState==FocusState.Unfocused)throw new InvalidOperationException("HDR input selection was not rendered");
                results.Add(new{theme,text,hit.Target,focused=box.FocusState!=FocusState.Unfocused,ratio,expectedInk,actualInk,scale,inputPaints=renderer.InputPaints,selectionPaints=renderer.SelectionPaints,unsupported=renderer.Unsupported.ToArray()});
            }
            await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=true,results,display=displayColor},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{passed=false,results,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{CloseOverlay();if(old==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=old;ApplyTheme();}
    }
}
