using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Luma.App;

// Observe routed input without taking capture away from Buttons, sliders or
// scrolling. A held pointer keeps its optical state until release/cancellation.
internal sealed class GlassInteraction
{
    private static readonly ConditionalWeakTable<FrameworkElement,GlassInteraction> bindings=new();
    private readonly FrameworkElement host;
    private readonly Stopwatch clock=new();
    private PlayerGlassBrush brush;
    private uint? pointer;
    private float from,target;
    private bool subscribed;
    private long lastFrame;
    private UIElement? root;
    private readonly PointerEventHandler rootEndHandler;
    internal static void Attach(FrameworkElement host,PlayerGlassBrush brush)
    {
        var binding=bindings.GetValue(host,key=>new(key,brush));
        if(!ReferenceEquals(binding.brush,brush)){binding.Stop();binding.brush=brush;}
    }
    private GlassInteraction(FrameworkElement host,PlayerGlassBrush brush)
    {
        this.host=host;this.brush=brush;rootEndHandler=RootEnd;
        host.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,e)=>
        {
            var point=e.GetCurrentPoint(host);
            if(pointer!=null||!point.IsInContact||point.Properties.IsRightButtonPressed)return;
            pointer=e.Pointer.PointerId;Change(1);
        }),true);
        host.AddHandler(UIElement.PointerReleasedEvent,new PointerEventHandler((_,e)=>End(e)),true);
        host.AddHandler(UIElement.PointerCanceledEvent,new PointerEventHandler((_,e)=>End(e)),true);
        host.AddHandler(UIElement.PointerCaptureLostEvent,new PointerEventHandler((_,e)=>
        {
            // A child can transfer capture while the same pointer is held.
            if(!e.GetCurrentPoint(host).IsInContact)End(e);
        }),true);
        host.Loaded+=(_,_)=>AttachRoot();if(host.IsLoaded)AttachRoot();
        host.Unloaded+=(_,_)=>
        {
            root?.RemoveHandler(UIElement.PointerReleasedEvent,rootEndHandler);
            root?.RemoveHandler(UIElement.PointerCanceledEvent,rootEndHandler);root=null;
            pointer=null;Stop();brush.SetPressure(0);
        };
    }
    private void AttachRoot()
    {
        if(root!=null)return;root=host.XamlRoot?.Content;
        root?.AddHandler(UIElement.PointerReleasedEvent,rootEndHandler,true);
        root?.AddHandler(UIElement.PointerCanceledEvent,rootEndHandler,true);
    }
    private void RootEnd(object sender,PointerRoutedEventArgs args)=>End(args);
    private void End(PointerRoutedEventArgs args)
    {if(pointer!=args.Pointer.PointerId)return;pointer=null;Change(0);}
    internal void Change(float value)
    {
        from=brush.Pressure;target=value;clock.Restart();lastFrame=-1;
        if(!subscribed){subscribed=true;CompositionTarget.Rendering+=Frame;}
    }
    private void Frame(object? sender,object args)
    {
        var frame=(long)(clock.Elapsed.TotalSeconds*60);
        if(AnimationCadence.Balanced&&lastFrame==frame)return;lastFrame=frame;
        var t=(float)Math.Clamp(clock.Elapsed.TotalMilliseconds/(target>from?120:240),0,1);
        var ease=t*t*(3-2*t);brush.SetPressure(from+(target-from)*ease);
        if(t>=1)Stop();
    }
    private void Stop(){if(subscribed)CompositionTarget.Rendering-=Frame;subscribed=false;clock.Stop();}
}
