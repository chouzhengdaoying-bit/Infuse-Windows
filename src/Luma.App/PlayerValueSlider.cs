using Microsoft.UI.Xaml;

using Microsoft.UI.Xaml.Automation;

using Microsoft.UI.Xaml.Automation.Peers;

using Microsoft.UI.Xaml.Automation.Provider;

using Microsoft.UI.Xaml.Controls;

using Microsoft.UI.Xaml.Input;

namespace Luma.App;



// Rounded slider with direct input; page controls supply their contrast palette.

internal sealed class PlayerValueSlider : UserControl

{

    private readonly Grid track=new(){Height=3,CornerRadius=new(1.5),VerticalAlignment=VerticalAlignment.Center,Background=UiTheme.Raw("#35FFFFFF")};

    private readonly Border fill=new(){Height=3,CornerRadius=new(1.5),HorizontalAlignment=HorizontalAlignment.Left,Background=UiTheme.Raw("#FFFFFF")};

    private readonly Border thumb=new(){Background=UiTheme.Raw("#FFFFFF"),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};

    private double value,minimum,maximum=1,thumbWidth=14,thumbHeight=14;

    private uint? dragPointer;

    public bool IsDragging{get;private set;}

    public double Minimum{get=>minimum;set{minimum=value;Render();}}

    public double Maximum{get=>maximum;set{maximum=Math.Max(minimum+.001,value);Render();}}

    public double Value{get=>value;set{var next=Math.Clamp(value,minimum,maximum);if(this.value==next)return;this.value=next;Render();}}

    public double ThumbWidth{get=>thumbWidth;set{thumbWidth=value;Render();}}

    public double ThumbHeight{get=>thumbHeight;set{thumbHeight=value;Render();}}

    public double SmallChange{get;set;}=.01;

    public string FillColor{set=>fill.Background=UiTheme.Raw(value);}

    public string TrackColor{set=>track.Background=UiTheme.Raw(value);}

    public string ThumbColor{set=>thumb.Background=UiTheme.Raw(value);}

    public event Action<double>? ValueChanged;

    public event Action? Committed;

    public PlayerValueSlider()

    {

        Height=40;IsTabStop=true;UseSystemFocusVisuals=true;var root=new Grid{Background=UiTheme.Raw("#00000000")};track.Children.Add(fill);root.Children.Add(track);root.Children.Add(thumb);Content=root;SizeChanged+=(_,_)=>Render();

        PointerPressed+=(_,e)=>{if(IsDragging||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed||!CapturePointer(e.Pointer))return;dragPointer=e.Pointer.PointerId;IsDragging=true;Focus(FocusState.Pointer);Move(e);e.Handled=true;};

        PointerMoved+=(_,e)=>{if(IsDragging&&dragPointer==e.Pointer.PointerId){Move(e);e.Handled=true;}};

        PointerReleased+=(_,e)=>{if(!IsDragging||dragPointer!=e.Pointer.PointerId)return;Move(e);FinishDrag();e.Handled=true;};

        PointerCanceled+=(_,e)=>{if(dragPointer==e.Pointer.PointerId)FinishDrag();};

        PointerCaptureLost+=(_,e)=>{if(dragPointer==e.Pointer.PointerId)FinishDrag();};

        Unloaded+=(_,_)=>FinishDrag();

        KeyDown+=(_,e)=>{var next=e.Key switch{Windows.System.VirtualKey.Left=>value-SmallChange,Windows.System.VirtualKey.Right=>value+SmallChange,Windows.System.VirtualKey.Home=>minimum,Windows.System.VirtualKey.End=>maximum,_=>double.NaN};if(!double.IsNaN(next)){Change(next);Committed?.Invoke();e.Handled=true;}};

    }

    private void FinishDrag()

    {

        if(!IsDragging)return;

        IsDragging=false;dragPointer=null;ReleasePointerCaptures();Committed?.Invoke();

    }

    private void Move(PointerRoutedEventArgs e)=>Change(minimum+Math.Clamp((e.GetCurrentPoint(this).Position.X-thumbWidth/2)/Math.Max(1,ActualWidth-thumbWidth),0,1)*(maximum-minimum));

    private void Change(double next){Value=next;ValueChanged?.Invoke(value);}

    private void Render(){var length=Math.Max(0,ActualWidth-thumbWidth);var progress=Math.Clamp((value-minimum)/Math.Max(.001,maximum-minimum),0,1);track.Margin=new(thumbWidth/2,0,thumbWidth/2,0);fill.Width=length*progress;thumb.Width=thumbWidth;thumb.Height=thumbHeight;thumb.CornerRadius=new(thumbHeight/2);thumb.Margin=new(length*progress,0,0,0);}

    private AutomationPeer? automationPeer;

    protected override AutomationPeer OnCreateAutomationPeer()=>automationPeer??=new SliderPeer(this);

    private sealed class SliderPeer(PlayerValueSlider owner):FrameworkElementAutomationPeer(owner),IRangeValueProvider

    {

        protected override string GetClassNameCore()=>"PlayerValueSlider";

        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Slider;

        protected override object? GetPatternCore(PatternInterface pattern)=>pattern==PatternInterface.RangeValue?this:base.GetPatternCore(pattern);

        public bool IsReadOnly=>false;public double Minimum=>owner.Minimum;public double Maximum=>owner.Maximum;public double Value=>owner.Value;public double SmallChange=>owner.SmallChange;public double LargeChange=>(Maximum-Minimum)/10;

        public void SetValue(double value)=>owner.DispatcherQueue.TryEnqueue(()=>{owner.Change(value);owner.Committed?.Invoke();});

    }

}

