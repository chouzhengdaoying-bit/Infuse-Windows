using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.CompilerServices;
using Windows.System;

namespace Luma.App;

// One routed-input policy covers library/detail/settings/player/dialog buttons.
// Native toggles, text editing and sliders keep their own immediate feedback.
internal static class ControlFeedback
{
    private static readonly ConditionalWeakTable<UIElement,object> roots=new();
    private static readonly ConditionalWeakTable<Control,Response> responses=new();
    private static readonly ConditionalWeakTable<Control,object> excluded=new();
    internal static void Exclude(Control control)=>excluded.GetValue(control,_=>new());
    private static readonly HashSet<Response> active=new();
    internal static bool MotionAllowed=true;
    public static void CancelAll(){foreach(var response in active.ToArray())response.Reset("window-deactivated");}
    public static void Install(FrameworkElement root)
    {
        if(roots.TryGetValue(root,out _))return;roots.Add(root,new());
        var held=new HashSet<Response>();Response? keyboard=null;
        root.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,args)=>
        {
            if(!args.GetCurrentPoint(root).Properties.IsLeftButtonPressed)return;
            if(Find(args.OriginalSource as DependencyObject) is {} control)
            {var response=responses.GetValue(control,key=>new(key));held.Add(response);response.Press();}
        }),true);
        void End(object sender,PointerRoutedEventArgs args){foreach(var response in held)response.Release();held.Clear();}
        root.AddHandler(UIElement.PointerReleasedEvent,new PointerEventHandler(End),true);
        root.AddHandler(UIElement.PointerCanceledEvent,new PointerEventHandler(End),true);
        root.AddHandler(UIElement.PointerCaptureLostEvent,new PointerEventHandler((sender,args)=>{if(!args.GetCurrentPoint(root).IsInContact)End(sender,args);}),true);
        root.PreviewKeyDown+=(_,args)=>
        {
            if(args.Handled||args.KeyStatus.WasKeyDown||args.Key is not(VirtualKey.Space or VirtualKey.Enter))return;
            if(Find(FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject) is {} control)
            {keyboard=responses.GetValue(control,key=>new(key));keyboard.Press();}
        };
        root.PreviewKeyUp+=(_,args)=>{if(args.Key is VirtualKey.Space or VirtualKey.Enter){keyboard?.Release();keyboard=null;}};
        root.Unloaded+=(_,_)=>{foreach(var response in held)response.Reset();held.Clear();keyboard?.Reset();keyboard=null;};
    }
    internal static async Task<object> CheckQaAsync(Control control)
    {
        if(!StartupTrace.LocalQa)throw new InvalidOperationException("Local diagnostics only");
        var response=responses.GetValue(control,key=>new(key));response.Press();var watch=System.Diagnostics.Stopwatch.StartNew();await Task.Delay(60);
        var pressed=response.Scale;var cancelledAttempts=0;string? cancelledReason=null;
        while(pressed>=.999&&watch.ElapsedMilliseconds<200){await Task.Delay(16);pressed=response.Scale;}
        if(!response.IsHeld&&response.LastResetReason is "window-deactivated" or "unloaded")
        {
            cancelledAttempts++;cancelledReason=response.LastResetReason;await Task.Delay(220);
            if(!control.IsLoaded)throw new InvalidOperationException("Diagnostic button was removed during sampling");
            response.Press();watch.Restart();await Task.Delay(60);pressed=response.Scale;
            while(pressed>=.999&&watch.ElapsedMilliseconds<200){await Task.Delay(16);pressed=response.Scale;}
        }
        var observedMs=watch.Elapsed.TotalMilliseconds;
        if(pressed>=.999||pressed<.94)throw new InvalidOperationException("Button press feedback missing or excessive: "+pressed+", "+response.Diagnostics);
        response.Release();await Task.Delay(280);
        var returned=response.Scale;
        if(Math.Abs(returned-1)>.001)throw new InvalidOperationException("Button feedback did not return");
        response.Press();await Task.Delay(20);response.Release();await Task.Delay(15);response.Press();await Task.Delay(20);response.Release();await Task.Delay(280);
        if(Math.Abs(response.Scale-1)>.001)throw new InvalidOperationException("Interrupted feedback did not settle");
        return new{pressed,returned,observedMs,cancelledAttempts,cancelledReason,interrupted=true};
    }
    private static Control? Find(DependencyObject? item)
    {
        Control? candidate=null;
        for(var node=item;node!=null;node=VisualTreeHelper.GetParent(node))
        {
            if(node is GlassNavigation)return null;
            if(candidate==null&&node is ButtonBase button)
            {
                if(button is ToggleButton||excluded.TryGetValue(button,out _)||!button.IsEnabled||button.Opacity<.01||button.ActualWidth<4)return null;
                candidate=button;
            }
        }
        return candidate;
    }
    private sealed class Response
    {
        private readonly Control control;
        private readonly ScaleTransform transform=new();
        private Storyboard? animation;
        private Transform? applied;
        private bool held;
        public double Scale=>transform.ScaleX;
        public bool IsHeld=>held;
        public string LastResetReason{get;private set;}="none";
        public string Diagnostics=>$"allowed={MotionAllowed}, held={held}, loaded={control.IsLoaded}, running={animation!=null}, width={control.ActualWidth}";
        public Response(Control control){this.control=control;control.Unloaded+=(_,_)=>Reset("unloaded");}
        public void Press(){if(held)return;held=true;active.Add(this);Animate(control.ActualWidth>240?.988:.972,85,false);}
        public void Release(){if(!held)return;held=false;Animate(1,240,true);}
        public void Reset(string reason="reset"){LastResetReason=reason;active.Remove(this);if(!held&&animation==null)return;held=false;animation?.Stop();animation=null;transform.ScaleX=transform.ScaleY=1;}
        private void Animate(double target,int duration,bool elastic)
        {
            if(!MotionAllowed){Reset("motion-disabled");return;}
            if(!ReferenceEquals(control.RenderTransform,applied)||applied==null)
            {
                if(control.RenderTransform is {} original){var group=new TransformGroup();group.Children.Add(original);group.Children.Add(transform);control.RenderTransform=applied=group;}
                else control.RenderTransform=applied=transform;
            }
            var from=transform.ScaleX;animation?.Stop();transform.ScaleX=transform.ScaleY=from;
            control.RenderTransformOrigin=new(.5,.5);
            var storyboard=new Storyboard();
            foreach(var property in new[]{"ScaleX","ScaleY"})
            {
                var track=new DoubleAnimationUsingKeyFrames();
                track.KeyFrames.Add(new LinearDoubleKeyFrame{KeyTime=TimeSpan.Zero,Value=from});
                for(var time=16;time<duration;time+=16)
                {
                    var t=time/(double)duration;var value=elastic?target+(from-target)*Math.Exp(-7*t)*(Math.Cos(9*t)+7d/9*Math.Sin(9*t)):from+(target-from)*(1-Math.Pow(1-t,3));
                    track.KeyFrames.Add(new LinearDoubleKeyFrame{KeyTime=TimeSpan.FromMilliseconds(time),Value=value});
                }
                track.KeyFrames.Add(new LinearDoubleKeyFrame{KeyTime=TimeSpan.FromMilliseconds(duration),Value=target});
                Storyboard.SetTarget(track,transform);Storyboard.SetTargetProperty(track,property);storyboard.Children.Add(track);
            }
            animation=storyboard;storyboard.Completed+=(_,_)=>{if(!ReferenceEquals(animation,storyboard))return;storyboard.Stop();animation=null;transform.ScaleX=transform.ScaleY=target;if(!held)active.Remove(this);};storyboard.Begin();
        }
    }
}
