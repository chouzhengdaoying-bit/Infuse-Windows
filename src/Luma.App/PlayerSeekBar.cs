using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
namespace Luma.App;

// A quiet, rounded seek rail. Dragging previews a position; release performs one exact seek.
internal sealed class PlayerSeekBar : UserControl
{
    private readonly Grid rail = new() { Height=8,CornerRadius=new(4),Background=UiTheme.Raw("#45FFFFFF"),VerticalAlignment=VerticalAlignment.Center };
    private readonly Border fill = new() { Height=8,CornerRadius=new(4),Background=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=HorizontalAlignment.Left };
    private readonly Border thumb = new() { Width=14,Height=14,CornerRadius=new(7),Background=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed };
    private double value,maximum=1;
    private uint? scrubPointer;
    public double Minimum=>0;
    public double Maximum {get=>maximum;set{var next=Math.Max(1,value);if(maximum==next)return;maximum=next;Render();}}
    public double Value {get=>value;set{if(!IsScrubbing){var next=Math.Clamp(value,0,maximum);if(this.value==next)return;this.value=next;Render();}}}
    public bool IsScrubbing {get;private set;}
    public bool IsHovering {get;private set;}
    public event Action<double>? Committed;
    public event Action<double>? Previewed;
    public event Action<double,double>? Hovered;
    public event Action? HoverEnded;
    public PlayerSeekBar()
    {
        Height=30;IsTabStop=true;UseSystemFocusVisuals=true;
        var root=new Grid{Background=UiTheme.Raw("#00000000")};rail.Children.Add(fill);root.Children.Add(rail);root.Children.Add(thumb);Content=root;
        AutomationProperties.SetName(this,UiStrings.Get("播放进度"));SizeChanged+=(_,_)=>Render();
        PointerEntered+=(_,e)=>{thumb.Visibility=Visibility.Visible;Render();Hover(e);};PointerExited+=(_,_)=>{if(!IsScrubbing){thumb.Visibility=Visibility.Collapsed;EndHover();}};
        PointerPressed+=(_,e)=>{if(IsScrubbing||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed||!CapturePointer(e.Pointer))return;scrubPointer=e.Pointer.PointerId;IsScrubbing=true;Focus(FocusState.Pointer);SetFromPointer(e);e.Handled=true;};
        PointerMoved+=(_,e)=>{if(IsScrubbing&&scrubPointer!=e.Pointer.PointerId)return;Hover(e);if(IsScrubbing){SetFromPointer(e);e.Handled=true;}};
        PointerReleased+=(_,e)=>{if(!IsScrubbing||scrubPointer!=e.Pointer.PointerId)return;SetFromPointer(e);FinishScrub(true);var point=e.GetCurrentPoint(this).Position;if(point.X<0||point.X>ActualWidth||point.Y<0||point.Y>ActualHeight)EndHover();e.Handled=true;};
        PointerCanceled+=(_,e)=>{if(scrubPointer==e.Pointer.PointerId)CancelScrub();};
        PointerCaptureLost+=(_,e)=>{if(scrubPointer==e.Pointer.PointerId)FinishScrub(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed);};
        Unloaded+=(_,_)=>CancelScrub();
        KeyDown+=(_,e)=>{var next=e.Key switch{Windows.System.VirtualKey.Left=>value-5,Windows.System.VirtualKey.Right=>value+5,Windows.System.VirtualKey.Home=>0,Windows.System.VirtualKey.End=>maximum,_=>double.NaN};if(double.IsNaN(next))return;Commit(next);e.Handled=true;};
    }
    private void CancelScrub()
        =>FinishScrub(false);
    private void FinishScrub(bool commit)
    {
        // Capture can be taken by a system dialog or lost when this control is
        // detached. Resume snapshot updates without committing a phantom seek.
        var wasScrubbing=IsScrubbing;IsScrubbing=false;scrubPointer=null;ReleasePointerCaptures();
        thumb.Visibility=Visibility.Collapsed;EndHover();
        // CaptureLost may arrive before Released on a normal mouse-up.
        // Complete exactly once, while genuine capture theft never seeks.
        if(wasScrubbing&&commit)Committed?.Invoke(value);
    }
    private void Hover(PointerRoutedEventArgs e){var x=Math.Clamp(e.GetCurrentPoint(this).Position.X,0,Math.Max(1,ActualWidth));IsHovering=true;Hovered?.Invoke(x/Math.Max(1,ActualWidth)*maximum,x);}
    private void EndHover(){IsHovering=false;HoverEnded?.Invoke();}
    private void SetFromPointer(PointerRoutedEventArgs e){value=Math.Clamp(e.GetCurrentPoint(this).Position.X/Math.Max(1,ActualWidth)*maximum,0,maximum);Render();Previewed?.Invoke(value);}
    private void Render(){var width=Math.Max(0,ActualWidth);var filled=width*value/maximum;
        // XAML already rounds layout to physical pixels. Keep the exact clock
        // and pointer position, but avoid a layout pass for identical pixels.
        var scale=XamlRoot?.RasterizationScale??1;
        if(!IsScrubbing && !IsHovering && fill.UseLayoutRounding && scale>0)
            filled=Math.Min(width,Math.Round(filled*scale,MidpointRounding.AwayFromZero)/scale);
        if(fill.Width!=filled)fill.Width=filled;
        if(thumb.Visibility==Visibility.Visible)thumb.Margin=new(Math.Clamp(filled-7,0,Math.Max(0,width-14)),0,0,0);}
    private void Commit(double next){Value=next;Committed?.Invoke(value);}
    private AutomationPeer? automationPeer;
    protected override AutomationPeer OnCreateAutomationPeer()=>automationPeer??=new SeekPeer(this);
    private sealed class SeekPeer(PlayerSeekBar owner) : FrameworkElementAutomationPeer(owner),IRangeValueProvider
    {
        protected override string GetClassNameCore()=>"PlayerSeekBar";
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Slider;
        protected override object? GetPatternCore(PatternInterface pattern)=>pattern==PatternInterface.RangeValue?this:base.GetPatternCore(pattern);
        public bool IsReadOnly=>false;public double Minimum=>0;public double Maximum=>owner.Maximum;public double Value=>owner.Value;public double SmallChange=>5;public double LargeChange=>60;
        public void SetValue(double value)=>owner.DispatcherQueue.TryEnqueue(()=>owner.Commit(value));
    }
}
