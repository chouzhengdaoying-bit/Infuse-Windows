using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task RunHdrMotionQaAsync()
    {
        var output=Path.Combine(AppContext.BaseDirectory,"hdr-motion-qa.json");var samples=new List<object>();
        var probe=new Border{Width=80,Height=40,Margin=new(40,120,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Background=UiTheme.Raw(Orange)};
        try
        {
            await SelectQaDisplayAsync();shell.Children.Add(probe);await Task.Delay(80,lifetime.Token);
            var baseline=probe.TransformToVisual(shell).TransformBounds(new(0,0,80,40));
            var exactChecks=0;
            void VerifyLocal()
            {
                var view=probe.TransformToVisual(shell);
                var o=view.TransformPoint(new(0,0));var x=view.TransformPoint(new(1,0));var y=view.TransformPoint(new(0,1));
                var actual=new Matrix3x2((float)(x.X-o.X),(float)(x.Y-o.Y),(float)(y.X-o.X),(float)(y.Y-o.Y),(float)o.X,(float)o.Y);
                var measured=hdrSceneRenderer!.LocalMatrixQa(probe,shell);
                if(measured!=actual)throw new InvalidOperationException($"Stale transform at step {exactChecks}: {measured} vs {actual}");
                exactChecks++;
            }
            VerifyLocal();VerifyLocal();
            probe.Scale=new(1.125f,.9f,1);VerifyLocal();probe.Scale=Vector3.One;VerifyLocal();
            probe.Translation=new(12.5f,4,0);VerifyLocal();probe.Translation=Vector3.Zero;VerifyLocal();
            var shift=new Microsoft.UI.Xaml.Media.TranslateTransform{X=35,Y=7};
            probe.RenderTransform=shift;VerifyLocal();shift.Y=4.25;VerifyLocal();
            probe.ClearValue(UIElement.RenderTransformProperty);VerifyLocal();
            var compositor=ElementCompositionPreview.GetElementVisual(shell).Compositor;
            using var move=compositor.CreateVector3KeyFrameAnimation();move.Target="Translation";move.Duration=TimeSpan.FromMilliseconds(1000);move.InsertKeyFrame(0,Vector3.Zero);move.InsertKeyFrame(1,new(200,0,0));
            using var scale=compositor.CreateVector3KeyFrameAnimation();scale.Target="Scale";scale.Duration=move.Duration;scale.InsertKeyFrame(0,Vector3.One);scale.InsertKeyFrame(1,new(1.5f,.7f,1));
            var stopHdr=HdrCompositionState.Dynamic(probe);probe.StartAnimation(move);probe.StartAnimation(scale);var timer=Stopwatch.StartNew();
            for(var index=0;index<5;index++)
            {
                await Task.Delay(120,lifetime.Token);var actual=probe.TransformToVisual(shell).TransformBounds(new(0,0,80,40));
                var matrix=hdrSceneRenderer!.LocalMatrixQa(probe,shell);var origin=Vector2.Transform(Vector2.Zero,matrix);var extent=Vector2.Transform(new(80,40),matrix)-origin;
                if(Math.Abs(origin.X-actual.X)>10||Math.Abs(origin.Y-actual.Y)>10||Math.Abs(extent.X-actual.Width)>10||Math.Abs(extent.Y-actual.Height)>10)throw new InvalidOperationException("HDR geometry diverged from the current compositor animation");
                samples.Add(new{milliseconds=timer.Elapsed.TotalMilliseconds,baseline,actual,hdrOrigin=origin,hdrExtent=extent,translation=probe.Translation,scale=probe.Scale,offset=probe.ActualOffset});
            }
            probe.StopAnimation(move);probe.StopAnimation(scale);stopHdr();probe.Translation=Vector3.Zero;probe.Scale=Vector3.One;
            await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=true,exactChecks,samples,display=displayColor},new JsonSerializerOptions{WriteIndented=true,IncludeFields=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=false,samples,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{shell.Children.Remove(probe);hdrSceneDirty=true;}
    }
}
