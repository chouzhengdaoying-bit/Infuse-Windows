using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using System.Numerics;
using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.DirectX;
using Windows.Storage.Streams;
using Luma.Core;
namespace Luma.App;

// Clear backdrop material, curved specular rims and an animated selection lens.
internal sealed class GlassNavigation : Grid
{
    private readonly UIElement coordinateSpace;
    private readonly Border lens = new(), material = new();
    private readonly Border movingLens=new();
    private readonly Grid lensHost=new(),movingLensHost=new();
    private readonly CompositionPropertySet lensMotion;
    private NavigationGlassSource? opticalSource;
    private bool opticalFrameSubscribed;
    private AnimationFrameProbe? opticalFrames;
    private long lastOpticalFrame=-1;
    private bool dragFrameDirty;
    private readonly Stopwatch motionClock=new();
    private Vector2 opticalPosition=new(LensLeft,LensTop),motionStart,motionTarget;
    private int motionDirection;
    private Vector2 opticalScale=Vector2.One,motionInitialScale=Vector2.One;
    private bool opticalMoving,stationaryPulse,pressExpanding,chromeBusy,chromePending;
    private Vector2 pressInitialScale=Vector2.One,pressInitialVelocity,opticalScaleVelocity;
    private float opticalRefraction=1,opticalRestOpacity,motionInitialRefraction=1,motionInitialRestOpacity;
    private long chromeGeneration;
    private const float LensTop=NavigationDockGeometry.Inset,LensLeft=LensTop,LensWidth=NavigationDockGeometry.LensWidth,LensRadius=NavigationDockGeometry.LensRadius,TabInset=NavigationDockGeometry.ContentInset;
    internal const double DockWidth=NavigationDockGeometry.Width,DockHeight=NavigationDockGeometry.Height,DockRadius=NavigationDockGeometry.Radius;
    private const float TabWidth=NavigationDockGeometry.ItemWidth,TabStep=NavigationDockGeometry.Step,TabHeight=NavigationDockGeometry.LensHeight;
    private readonly StackPanel tabs = new() { Orientation=Orientation.Horizontal,Spacing=4,Margin=new Thickness(TabInset,LensTop,TabInset,LensTop) };
    private readonly StackPanel accentTabs=new(){Orientation=Orientation.Horizontal,Spacing=4};
    private readonly Grid captureHost=new(){Opacity=0,IsHitTestVisible=false};
    public bool IsOpticalMoving=>opticalMoving&&(!stationaryPulse||motionClock.IsRunning);
    private readonly List<Button> buttons = [];
    private readonly (string Route,string Title,string Icon)[] entries = [("Home","主屏幕","play"),("Files","文件","folder"),("Settings","设置","gear"),("Search","搜索","search")];
    private string accent="#FF8000";
    private int active;
    private bool ready, pressed, dragging, suppressClick, capturing, keyboardInput, selectionInitialized,selectionVisualPending;
    private readonly List<(FrameworkElement Idle,FrameworkElement Selected)> icons=[];
    private int pressedTab=-1,pressStart=-1;
    private object? chromeCaptureQa;
    private readonly DispatcherTimer settledGeometry=new(){Interval=TimeSpan.FromMilliseconds(180)};
    private Point pressPoint;
    public event Action<string>? Navigated;
    public event Action? GeometryChanged;
    public IEnumerable<FrameworkElement> GlassHosts=>[material,lens];
    internal object CheckRestingGeometry(Func<FrameworkElement,FrameworkElement,bool,Rect?> contour)
    {
        var surface=contour(material,this,false)??throw new InvalidOperationException("Dock absent from rendered frame");
        var selection=contour(lens,this,false)??throw new InvalidOperationException("Selected lens absent from rendered frame");
        var expectedX=NavigationDockGeometry.Left(active);
        if(StartupTrace.LocalQa&&chromeCaptureQa==null)throw new InvalidOperationException("Glyph atlas did not pass its rendered alignment check");
        if(Math.Abs(selection.X-expectedX)>.05||Math.Abs(selection.Y-LensTop)>.05||Math.Abs(selection.Width-LensWidth)>.05||Math.Abs(selection.Height-TabHeight)>.05)
            throw new InvalidOperationException($"Rendered dock selection differs from its contour: {active}, actual={selection}, expected={expectedX},{LensTop},{LensWidth},{TabHeight}");
        var outerRim=contour(material,this,true);var innerRim=contour(lens,this,true);
        bool Matches(Rect? rim,Rect body)=>rim is {} r&&Math.Abs(r.X-body.X)<.05&&Math.Abs(r.Y-body.Y)<.05&&Math.Abs(r.Width-body.Width)<.05&&Math.Abs(r.Height-body.Height)<.05;
        if(!Matches(outerRim,surface)||!Matches(innerRim,selection))throw new InvalidOperationException("Visible bevel differs from its material contour");
        return new{active,outer=surface,inner=selection,outerRim,innerRim,topGap=selection.Top-surface.Top,bottomGap=surface.Bottom-selection.Bottom,radius=material.CornerRadius.TopLeft,lensRadius=lens.CornerRadius.TopLeft,dpi=XamlRoot.RasterizationScale,chromeCaptureQa};
    }
    public GlassNavigation(UIElement coordinateSpace,string accent="#FF8000")
    {
        this.accent=accent;
        // Only the material owns the rounded contour. The transparent gesture
        // host must allow a held lens to bulge beyond that contour.
        this.coordinateSpace=coordinateSpace;Width=DockWidth;Height=DockHeight;Background=UiTheme.Raw("#00000000");UseLayoutRounding=false;
        accentTabs.Background=UiTheme.Raw("#00000000");
        captureHost.HorizontalAlignment=HorizontalAlignment.Left;captureHost.VerticalAlignment=VerticalAlignment.Top;captureHost.Margin=new(TabInset,LensTop,TabInset,LensTop);captureHost.Children.Add(accentTabs);Children.Add(captureHost);AutomationProperties.SetAccessibilityView(captureHost,Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        // The bevel defines the contour. A downward ThemeShadow made the
        // lower frame look thicker and its equal inset appear larger.
        material.CornerRadius=new CornerRadius(DockRadius);material.UseLayoutRounding=false;Children.Add(material);
        lens.Width=LensWidth;lens.Height=TabHeight;lens.CornerRadius=new CornerRadius(LensRadius);lens.IsHitTestVisible=false;lensHost.Children.Add(lens);Children.Add(lensHost);
        var navigationStyle=UiStyles.GlassButton();
        foreach(var entry in entries)
        {
            var content=new StackPanel {Spacing=2,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var idle=UiIcons.DrawNavigation(entry.Icon,32,"#111111");
            icons.Add((idle,UiIcons.DrawNavigation(entry.Icon,32,accent,true)));content.Children.Add(idle);
            var label=UiTheme.Label(entry.Title,15,true);label.FontWeight=Microsoft.UI.Text.FontWeights.Medium;content.Children.Add(label);
            var b=new Button {Content=content,Width=TabWidth,Height=TabHeight,Padding=new Thickness(0),BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(36),Background=UiTheme.Raw("#00000000"),Style=navigationStyle,UseSystemFocusVisuals=false};
            b.GotFocus+=(_,_)=>{if(keyboardInput&&b.FocusState==FocusState.Keyboard){lens.BorderBrush=UiTheme.Raw(accent);lens.BorderThickness=new(.7);}};
            b.LostFocus+=(_,_)=>UiTheme.GlassRim(lens,.45);
            AutomationProperties.SetName(b,UiStrings.Get(entry.Title));
            b.Click+=(_,_)=>{if(!suppressClick)RequestNavigation(entry.Route);};buttons.Add(b);tabs.Children.Add(b);
        }
        Children.Add(tabs);
        movingLens.Width=LensWidth;movingLens.Height=TabHeight;movingLens.CornerRadius=new(LensRadius);
        movingLens.HorizontalAlignment=HorizontalAlignment.Left;movingLens.VerticalAlignment=VerticalAlignment.Top;
        movingLens.IsHitTestVisible=false;movingLens.Visibility=Visibility.Collapsed;
        // The clear and blurred layers share one bevel profile/brightness,
        // so their optical crossfade doesn't brighten then dim the edge.
        UiTheme.GlassRim(movingLens,.45);movingLensHost.Children.Add(movingLens);Children.Add(movingLensHost);
        var compositor=ElementCompositionPreview.GetElementVisual(this).Compositor;
        lensMotion=compositor.CreatePropertySet();lensMotion.InsertVector3("Position",new(LensLeft,LensTop,0));lensMotion.InsertVector3("Scale",Vector3.One);
        HdrCompositionState.Pose HdrLensPose()
        {
            if(motionClock.IsRunning)SampleMotion();
            return new(Matrix3x2.CreateScale(opticalScale,new(0,TabHeight/2))*Matrix3x2.CreateTranslation(opticalPosition));
        }
        HdrCompositionState.Register(lensHost,HdrLensPose);HdrCompositionState.Register(movingLensHost,HdrLensPose);
        HdrCompositionState.Register(lens,()=>new(Opacity:opticalMoving?opticalRestOpacity:1));
        HdrCompositionState.Register(movingLens,()=>new(Opacity:opticalMoving?1-opticalRestOpacity:0));
        // XAML transform facades and GetElementVisual cannot be used on the
        // same element. Keep these hosts facade-only; opacity/rims belong to
        // their child borders. TransformToVisual then sees the actual motion.
        foreach(var layer in new[]{lensHost,movingLensHost})
        {
            layer.Width=LensWidth;layer.Height=TabHeight;layer.HorizontalAlignment=HorizontalAlignment.Left;layer.VerticalAlignment=VerticalAlignment.Top;layer.IsHitTestVisible=false;
            layer.UseLayoutRounding=false;layer.CenterPoint=new(0,TabHeight/2,0);
            var follow=compositor.CreateExpressionAnimation("Motion.Position");follow.SetReferenceParameter("Motion",lensMotion);follow.Target="Translation";layer.StartAnimation(follow);
            var scale=compositor.CreateExpressionAnimation("Motion.Scale");scale.SetReferenceParameter("Motion",lensMotion);scale.Target="Scale";layer.StartAnimation(scale);
        }
        coordinateSpace.AddHandler(KeyDownEvent,new KeyEventHandler((_,e)=>{if(e.Key==Windows.System.VirtualKey.Tab)keyboardInput=true;}),true);
        AutomationProperties.SetName(this,UiStrings.Get("底部导航栏"));
        ToolTipService.SetToolTip(this,UiStrings.Content("点击或按住滑动切换页面"));
        AddHandler(PointerPressedEvent,new PointerEventHandler(OnPressed),true);
        AddHandler(PointerMovedEvent,new PointerEventHandler(OnMoved),true);
        AddHandler(PointerReleasedEvent,new PointerEventHandler(OnReleased),true);
        PointerCanceled+=(_,_)=>{if(!capturing)FinishPointer(false);};
        PointerCaptureLost+=(_,e)=>
        {
            // A child Button also raises this routed event when capture moves
            // to the dock. Its loss must not cancel the dock's own gesture.
            if(!capturing&&pressed&&!(PointerCaptures?.Any(p=>p.PointerId==e.Pointer.PointerId)??false))
                FinishPointer(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed);
        };
        Loaded+=(_,_)=>{settledGeometry.Tick-=OnSettledGeometry;settledGeometry.Tick+=OnSettledGeometry;ready=true;SetSelection(active,false);QueueChromeCapture();};
        Unloaded+=(_,_)=>{ready=false;settledGeometry.Stop();settledGeometry.Tick-=OnSettledGeometry;EndOpticalMotion();chromeGeneration++;opticalSource?.Dispose();opticalSource=null;if(movingLens.Background is PlayerGlassBrush moving)moving.ReleaseVideo();};
        RefreshMaterial(accent,false);
    }
    private void OnSettledGeometry(object? sender,object args){settledGeometry.Stop();GeometryChanged?.Invoke();}
    public void RefreshMaterial(string color,bool redrawIcons=true)
    {
        accent=color;if(material.Background is PlayerGlassBrush previous)previous.ReleaseVideo();material.Background=UiTheme.Glass();
        if(redrawIcons)for(int i=0;i<icons.Count;i++)icons[i]=(UiIcons.DrawNavigation(entries[i].Icon,32,"#111111"),UiIcons.DrawNavigation(entries[i].Icon,32,accent,true));
        selectionInitialized=false;
        lens.Opacity=1;
        if(lens.Background is PlayerGlassBrush oldSelection)oldSelection.ReleaseVideo();
        lens.Background=UiTheme.Glass();UiTheme.GlassRim(lens,.45);
        if(lens.Background is PlayerGlassBrush selectionTint)selectionTint.SetSelected(true);
        if(material.Background is PlayerGlassBrush glass)glass.SetGeometry(DockWidth,DockHeight,DockHeight/2);
        if(lens.Background is PlayerGlassBrush selection)selection.SetGeometry(LensWidth,TabHeight,LensRadius);
        if(movingLens.Background is PlayerGlassBrush oldMoving)oldMoving.ReleaseVideo();
        movingLens.Background=UiTheme.Glass();
        if(movingLens.Background is PlayerGlassBrush moving)moving.SetMoving(true);
        BuildAccentChrome();
        SetSelection(active,false);
        QueueChromeCapture();
        UiTheme.TrackGlass(material,interactive:false);UiTheme.TrackGlass(lens,interactive:false);
    }
    public void Select(string route,bool animate=true)
    {
        var index=Array.FindIndex(entries,x=>x.Route==route);SetSelection(index<0?0:index,animate);
    }
    public void RefreshLanguage()
    {
        for(int i=0;i<buttons.Count;i++)
        {((TextBlock)((StackPanel)buttons[i].Content).Children[1]).Text=UiStrings.Get(entries[i].Title);AutomationProperties.SetName(buttons[i],UiStrings.Get(entries[i].Title));}
        AutomationProperties.SetName(this,UiStrings.Get("底部导航栏"));ToolTipService.SetToolTip(this,UiStrings.Content(UiStrings.Get("点击或按住滑动切换页面")));
        BuildAccentChrome();QueueChromeCapture();
    }
    private void BuildAccentChrome()
    {
        accentTabs.Children.Clear();
        foreach(var entry in entries)
        {
            var content=new StackPanel{Spacing=2,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            content.Children.Add(UiIcons.DrawNavigation(entry.Icon,32,accent,true));
            var label=UiTheme.Label(entry.Title,15,color:accent);label.FontWeight=Microsoft.UI.Text.FontWeights.Medium;content.Children.Add(label);
            var cell=new Grid{Width=TabWidth,Height=TabHeight};cell.Children.Add(content);accentTabs.Children.Add(cell);
            foreach(var item in new DependencyObject[]{cell,content,label})AutomationProperties.SetAccessibilityView(item,Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        }
    }
    private void SetSelection(int index,bool animate,bool settle=false)
    {
        animate&=ControlFeedback.MotionAllowed;
        dragFrameDirty=false;
        var previous=active;var changed=!selectionInitialized||index!=active;
        active=index;
        if(changed&&!animate)ApplySelectionIcons();
        if(changed&&animate){selectionInitialized=true;selectionVisualPending=true;}
        if(!ready||animate&&!changed&&!settle)return;
        var visual=lensMotion;var target=new Vector3(LensLeft+TabStep*active,LensTop,0);
        if(animate)
        {
            if(motionClock.IsRunning)SampleMotion();
            motionStart=opticalPosition;motionInitialScale=opticalScale;motionTarget=new(target.X,target.Y);stationaryPulse=false;
            // Bounded overshoot keeps even a three-tab jump inside the dock.
            var direction=index!=previous?Math.Sign(index-previous):Math.Sign(target.X-opticalPosition.X);
            motionDirection=direction;visual.StopAnimation("Position");visual.InsertVector3("Position",new(opticalPosition,0));
            motionClock.Reset();motionClock.Restart();
            visual.StopAnimation("Scale");visual.InsertVector3("Scale",new(opticalScale,1));
            var move=visual.Compositor.CreateVector3KeyFrameAnimation();move.Duration=TimeSpan.FromMilliseconds(NavigationLensMotion.MoveMilliseconds);
            var bounce=visual.Compositor.CreateVector3KeyFrameAnimation();bounce.Duration=move.Duration;
            var ease=AnimationCadence.Easing(visual.Compositor);
            foreach(var time in AnimationCadence.Samples(NavigationLensMotion.MoveMilliseconds,48))
            {
                var progress=(float)(time/NavigationLensMotion.MoveMilliseconds);
                var frame=NavigationLensMotion.Sample(time,motionStart,motionTarget,direction,LensWidth,motionInitialScale);
                move.InsertKeyFrame(progress,new(frame.Position,0),ease);
                bounce.InsertKeyFrame(progress,new(frame.Scale,1),ease);
            }
            visual.StartAnimation("Position",move);visual.StartAnimation("Scale",bounce);
            BeginOpticalMotion();StartOpticalFrames();StartupTrace.Mark("dock-motion-start");
        }else {visual.StopAnimation("Position");visual.StopAnimation("Scale");visual.InsertVector3("Position",target);visual.InsertVector3("Scale",Vector3.One);opticalScale=Vector2.One;opticalPosition=new(target.X,target.Y);EndOpticalMotion();}
        // The selected glyph atlas is independent of the destination. Reuse it
        // throughout movement instead of blocking every click on an RTB readback.
        if(!animate)GeometryChanged?.Invoke();
        if(animate){settledGeometry.Stop();settledGeometry.Start();}
    }
    private void ApplySelectionIcons()
    {
        for(int i=0;i<buttons.Count;i++)
        {
            var content=(StackPanel)buttons[i].Content;var icon=i==active?icons[i].Selected:icons[i].Idle;
            if(!ReferenceEquals(content.Children[0],icon))content.Children[0]=icon;
            ((TextBlock)content.Children[1]).Foreground=UiTheme.TextBrush(i==active?accent:"#111111");
        }
        selectionInitialized=true;selectionVisualPending=false;
    }
    private void StartPressResponse(bool expanding)
    {
        dragFrameDirty=false;
        if(!ready||!ControlFeedback.MotionAllowed)return;
        if(motionClock.IsRunning)SampleMotion();
        pressInitialScale=opticalScale;pressInitialVelocity=opticalScaleVelocity;
        // A quick tap has an impulse; holding instead keeps the expanded target.
        if(!expanding&&pressInitialScale.X<1.04f)
            pressInitialVelocity=Vector2.Max(pressInitialVelocity,new(1.2f,1.6f));
        stationaryPulse=true;pressExpanding=expanding;
        motionTarget=new(LensLeft+TabStep*active,LensTop);
        var visual=lensMotion;
        visual.StopAnimation("Position");visual.StopAnimation("Scale");
        var offset=visual.Compositor.CreateVector3KeyFrameAnimation();offset.Duration=TimeSpan.FromMilliseconds(NavigationLensMotion.PulseMilliseconds);
        var scale=visual.Compositor.CreateVector3KeyFrameAnimation();scale.Duration=offset.Duration;
        var ease=AnimationCadence.Easing(visual.Compositor);
        foreach(var time in AnimationCadence.Samples(NavigationLensMotion.PulseMilliseconds,80))
        {
            var t=(float)(time/NavigationLensMotion.PulseMilliseconds);var frame=NavigationLensMotion.SamplePress(time,motionTarget,LensWidth,pressInitialScale,pressInitialVelocity,expanding);
            offset.InsertKeyFrame(t,new(frame.Position,0),ease);scale.InsertKeyFrame(t,new(frame.Scale,1),ease);
        }
        motionClock.Restart();visual.StartAnimation("Position",offset);visual.StartAnimation("Scale",scale);
        BeginOpticalMotion();StartOpticalFrames();StartupTrace.Mark(expanding?"dock-press-expand":"dock-press-release");
    }
    private void OnPressed(object sender,PointerRoutedEventArgs e)
    {
        if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
        keyboardInput=false;UiTheme.GlassRim(lens,.45);
        var local=e.GetCurrentPoint(this).Position;
        pressedTab=NavigationDockGeometry.Hit((float)local.X,(float)local.Y,active);
        if(pressedTab<0)return;
        pressStart=active;pressed=true;dragging=false;suppressClick=true;pressPoint=e.GetCurrentPoint(coordinateSpace).Position;
        capturing=true;CapturePointer(e.Pointer);capturing=false;e.Handled=true;
        StartupTrace.Mark("dock-pointer-down");
        if(pressedTab==active)StartPressResponse(true);else SetSelection(pressedTab,true,true);
    }
    private void OnMoved(object sender,PointerRoutedEventArgs e)
    {
        if(!pressed)return;
        if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed){FinishPointer(true);return;}
        var position=e.GetCurrentPoint(coordinateSpace).Position;var dx=position.X-pressPoint.X;var dy=position.Y-pressPoint.Y;
        if(!dragging&&Math.Sqrt(dx*dx+dy*dy)>6)
        {
            dragging=true;
            var rest=ElementCompositionPreview.GetElementVisual(lens);var move=ElementCompositionPreview.GetElementVisual(movingLens);
            rest.StopAnimation("Opacity");move.StopAnimation("Opacity");rest.Opacity=0;move.Opacity=1;
        }
        if(dragging){
            if(motionClock.IsRunning){SampleMotion();motionClock.Stop();stationaryPulse=false;}
            stationaryPulse=false;opticalScaleVelocity=Vector2.Zero;if(!opticalMoving)BeginOpticalMotion();
            opticalRefraction=1;opticalRestOpacity=0;
            var centre=e.GetCurrentPoint(this).Position.X;
            var targetX=(float)Math.Clamp(centre-LensWidth/2,LensLeft,LensLeft+TabStep*3);
            var frame=NavigationLensMotion.SampleDrag((float)centre,opticalPosition.X+LensWidth*opticalScale.X/2,LensWidth,LensTop,LensLeft+LensWidth/2,LensLeft+3*TabStep+LensWidth/2);
            opticalScale=frame.Scale;opticalPosition=frame.Position;
            if(StartupTrace.Enabled)StartupTrace.Mark("dock-drag-shape",new{scaleX=opticalScale.X,scaleY=opticalScale.Y,x=opticalPosition.X,y=opticalPosition.Y});
            var visual=lensMotion;visual.StopAnimation("Position");visual.StopAnimation("Scale");
            // High polling-rate mice can deliver many moves per display frame.
            // Keep the latest pointer geometry and commit/draw it once per frame.
            dragFrameDirty=true;StartOpticalFrames();
            pressedTab=Math.Clamp((int)Math.Round((targetX-LensLeft)/TabStep),0,3);e.Handled=true;
        }
    }
    private void OnReleased(object sender,PointerRoutedEventArgs e)
    {
        if(StartupTrace.Enabled)StartupTrace.Mark("dock-pointer-up",new{pressed,dragging,pressedTab});
        if(!pressed)return;e.Handled=true;FinishPointer(true);
    }
    private void FinishPointer(bool commit)
    {
        if(!pressed)return;
        StartupTrace.Mark(commit?"dock-pointer-commit":"dock-pointer-cancel");
        var wasDragging=dragging;var destination=pressedTab;var original=pressStart;
        // Mouse release may report CaptureLost before PointerReleased. Make
        // completion idempotent, and commit its last dragged tab in either order.
        pressed=false;dragging=false;ReleasePointerCaptures();suppressClick=false;pressedTab=pressStart=-1;
        if(!commit){SetSelection(Math.Max(0,original),true,true);return;}
        if(destination>=0&&destination!=original){SetSelection(destination,true,true);Navigated?.Invoke(entries[destination].Route);}
        else if(wasDragging)SetSelection(active,true,true);
        else if(stationaryPulse)StartPressResponse(false);
    }

    private void RequestNavigation(string destination)
    {
        var index=Array.FindIndex(entries,x=>x.Route==destination);
        if(index==active){StartPressResponse(pressed);return;}
        SetSelection(index<0?0:index,true,true);
        Navigated?.Invoke(destination);
    }
    private void SampleMotion()
    {
        var time=motionClock.Elapsed.TotalMilliseconds;
        if(AnimationCadence.Balanced)time=AnimationPerformancePolicy.QuantizeTime(time);
        var frame=stationaryPulse?NavigationLensMotion.SamplePress(time,motionTarget,LensWidth,pressInitialScale,pressInitialVelocity,pressExpanding)
            :NavigationLensMotion.Sample(time,motionStart,motionTarget,motionDirection,LensWidth,motionInitialScale);
        opticalPosition=frame.Position;opticalScale=frame.Scale;opticalScaleVelocity=frame.ScaleVelocity;
        var optics=NavigationLensMotion.SampleOptics(time,stationaryPulse?NavigationLensMotion.PulseMilliseconds:NavigationLensMotion.MoveMilliseconds,!stationaryPulse||!pressExpanding,motionInitialRefraction,motionInitialRestOpacity);
        opticalRefraction=optics.Refraction;opticalRestOpacity=optics.RestOpacity;
    }
    internal void RefreshDisplaySurface()
    {
        chromeGeneration++;
        if(!ready)return;
        EnsureOpticalSource();
        QueueChromeCapture();
    }
    private void EnsureOpticalSource()
    {
        if(opticalSource!=null&&!ReferenceEquals(opticalSource.Device,UiCanvasDevice.Current))
        {
            if(movingLens.Background is PlayerGlassBrush moving)moving.ReleaseVideo();
            opticalSource.Dispose();opticalSource=null;
        }
        opticalSource??=new NavigationGlassSource(ElementCompositionPreview.GetElementVisual(this).Compositor);
    }
    public void SetBackdrop(CanvasBitmap bitmap,Matrix3x2 transform)
    {
        if(!ready||!ReferenceEquals(bitmap.Device,UiCanvasDevice.Current))return;
        try{EnsureOpticalSource();opticalSource!.SetBackdrop(bitmap,transform);if(opticalMoving)PaintMovingFrame();}
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {StartupTrace.Mark("dock-backdrop-failed",new{error=ex.Message});ApplySelectionIcons();EndOpticalMotion();}
    }
    private void BeginOpticalMotion()
    {
        if(!ready)return;
        // During motion the lens itself owns selection colour and weight.
        // Uncovered portions must return to the idle shape immediately.
        for(int i=0;i<buttons.Count;i++)
        {
            var content=(StackPanel)buttons[i].Content;
            if(!ReferenceEquals(content.Children[0],icons[i].Idle))content.Children[0]=icons[i].Idle;
            ((TextBlock)content.Children[1]).Foreground=UiTheme.TextBrush("#111111");
        }
        selectionVisualPending=true;
        motionInitialRefraction=opticalMoving?opticalRefraction:1;
        motionInitialRestOpacity=opticalMoving?opticalRestOpacity:0;
        opticalMoving=true;
        var rest=ElementCompositionPreview.GetElementVisual(lens);rest.StopAnimation("Opacity");rest.Opacity=motionInitialRestOpacity;
        var move=ElementCompositionPreview.GetElementVisual(movingLens);move.StopAnimation("Opacity");move.Opacity=1-motionInitialRestOpacity;
        var movement=stationaryPulse?NavigationLensMotion.PulseMilliseconds:NavigationLensMotion.MoveMilliseconds;
        var returning=!dragging&&(!stationaryPulse||!pressExpanding);
        var duration=movement+(returning?NavigationLensMotion.OpticalReturnMilliseconds:0);
        var blur=rest.Compositor.CreateScalarKeyFrameAnimation();blur.Duration=TimeSpan.FromMilliseconds(duration);
        var clear=rest.Compositor.CreateScalarKeyFrameAnimation();clear.Duration=blur.Duration;
        var ease=AnimationCadence.Easing(rest.Compositor);
        foreach(var time in AnimationCadence.Samples(duration,60))
        {
            var progress=(float)(time/duration);var optics=NavigationLensMotion.SampleOptics(time,movement,returning,motionInitialRefraction,motionInitialRestOpacity);
            blur.InsertKeyFrame(progress,optics.RestOpacity,ease);clear.InsertKeyFrame(progress,1-optics.RestOpacity,ease);
        }
        rest.StartAnimation("Opacity",blur);move.StartAnimation("Opacity",clear);
        movingLens.Visibility=Visibility.Visible;PaintMovingFrame();StartupTrace.Mark("dock-lens-clear");
    }
    private void PaintMovingFrame()
    {
        if(!ready||!opticalMoving&&!motionClock.IsRunning)return;
        var elapsed=motionClock.Elapsed.TotalMilliseconds;
        if(motionClock.IsRunning)SampleMotion();
        try
        {
            EnsureOpticalSource();
            if(movingLens.Background is PlayerGlassBrush moving)opticalSource!.Paint(moving,opticalPosition.X,opticalPosition.Y,LensWidth,TabHeight,LensRadius,opticalScale,opticalRefraction);
        }
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {
            StartupTrace.Mark("dock-optics-failed",new{error=ex.Message});
            ApplySelectionIcons();EndOpticalMotion();return;
        }
        if(stationaryPulse)
        {
            if(elapsed>=NavigationLensMotion.PulseMilliseconds)
            {
                opticalScaleVelocity=Vector2.Zero;
                if(pressExpanding){motionClock.Stop();StopOpticalFrames();}
                else
                {
                    if(selectionVisualPending)ApplySelectionIcons();
                    if(elapsed>=NavigationLensMotion.PulseMilliseconds+NavigationLensMotion.OpticalReturnMilliseconds)EndOpticalMotion();
                }
                // Held glass stays expanded and transparent until release.
            }
            return;
        }
        if(motionClock.IsRunning&&elapsed>=NavigationLensMotion.GlyphSelectionMilliseconds&&selectionVisualPending)ApplySelectionIcons();
        // Arriving after a switch/drag never triggers the stationary press
        // response, even if the pointer remains down at the destination.
        if(motionClock.IsRunning&&elapsed>=NavigationLensMotion.MoveMilliseconds+NavigationLensMotion.OpticalReturnMilliseconds)
        {if(pressed)StartPressResponse(true);else EndOpticalMotion();}
    }
    private void EndOpticalMotion()
    {
        var wasMoving=opticalMoving;
        opticalMoving=false;stationaryPulse=false;dragFrameDirty=false;StopOpticalFrames();motionClock.Reset();
        var rest=ElementCompositionPreview.GetElementVisual(lens);var move=ElementCompositionPreview.GetElementVisual(movingLens);
        rest.StopAnimation("Opacity");move.StopAnimation("Opacity");
        opticalRefraction=0;opticalRestOpacity=1;
        rest.Opacity=1;move.Opacity=0;movingLens.Visibility=Visibility.Collapsed;
        // The HDR scheduler may have rendered the penultimate translucent
        // frame before this callback. Invalidate once after hiding the lens.
        if(ready&&wasMoving)GeometryChanged?.Invoke();
        if(ready)StartupTrace.Mark("dock-lens-blurred");
    }
    private void StartOpticalFrames()
    {
        if(opticalFrameSubscribed)return;
        opticalFrameSubscribed=true;lastOpticalFrame=-1;opticalFrames=AnimationFrameProbe.Start("dock-optics");
        CompositionTarget.Rendering+=OnOpticalRendering;
    }
    private void OnOpticalRendering(object? sender,object args)
    {
        if(AnimationCadence.Balanced)
        {
            var time=dragging&&args is RenderingEventArgs rendering?rendering.RenderingTime.TotalMilliseconds:motionClock.Elapsed.TotalMilliseconds;
            var frame=(long)Math.Floor(time*.06);
            if(frame==lastOpticalFrame)return;lastOpticalFrame=frame;
        }
        if(dragFrameDirty)
        {
            dragFrameDirty=false;var visual=lensMotion;
            visual.InsertVector3("Position",new(opticalPosition,0));visual.InsertVector3("Scale",new(opticalScale,1));
        }
        opticalFrames?.Frame(args);PaintMovingFrame();
    }
    private void StopOpticalFrames()
    {
        if(!opticalFrameSubscribed)return;
        opticalFrameSubscribed=false;CompositionTarget.Rendering-=OnOpticalRendering;
        opticalFrames?.Dispose();opticalFrames=null;
    }
    private void QueueChromeCapture(){if(ready)_ = CaptureChromeAsync();}
    private async Task CaptureChromeAsync()
    {
        if(chromeBusy){chromePending=true;return;}
        if(!ready||accentTabs.ActualWidth<1||accentTabs.ActualHeight<1)return;
        using var renderWork=GlassRenderWork.TryBegin();if(renderWork==null)return;
        chromeBusy=true;var generation=chromeGeneration;
        try
        {
            // A transparent full-panel background pins the render bounds to
            // the layout bounds instead of the tight glyph ink rectangle.
            // Native DPI avoids magnifying that capture unnecessarily.
            var capture=new RenderTargetBitmap();await capture.RenderAsync(accentTabs);
            if(!ready||generation!=chromeGeneration)return;
            var buffer=await capture.GetPixelsAsync();if(!ready||generation!=chromeGeneration||buffer.Length==0)return;
            if(StartupTrace.LocalQa)
            {
                var pixels=new byte[buffer.Length];using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(pixels);
                var dpi=XamlRoot.RasterizationScale;var expected=accentTabs.ActualWidth*dpi;
                if(Math.Abs(capture.PixelWidth-expected)>1||Math.Abs(capture.PixelHeight-accentTabs.ActualHeight*dpi)>1)
                    throw new InvalidOperationException("Glyph capture uses ink bounds instead of full layout bounds");
                var left=capture.PixelWidth;var right=-1;
                for(var y=0;y<capture.PixelHeight*.55;y++)for(var x=(int)(TabStep*dpi);x<(TabStep+TabWidth)*dpi;x++)
                    if(pixels[(y*capture.PixelWidth+x)*4+3]>180){left=Math.Min(left,x);right=Math.Max(right,x);}
                var error=(left+right)/2d/dpi-(TabStep+TabWidth/2);
                if(right<left||Math.Abs(error)>1)throw new InvalidOperationException("Captured folder glyph does not align with the live tab");
                chromeCaptureQa=new{width=capture.PixelWidth,height=capture.PixelHeight,dpi,folderCenterErrorDip=error};
                StartupTrace.RecordDuration("dock-accent-pixels",Enumerable.Range(0,pixels.Length/4).Count(i=>pixels[i*4+2]>150&&pixels[i*4]<80&&pixels[i*4+3]>150));
            }
            var bitmap=CanvasBitmap.CreateFromBytes(UiCanvasDevice.Current,buffer,capture.PixelWidth,capture.PixelHeight,DirectXPixelFormat.B8G8R8A8UIntNormalized,96);
            var origin=accentTabs.TransformToVisual(this).TransformPoint(new Point(0,0));
            EnsureOpticalSource();opticalSource!.SetChrome(bitmap,new Matrix3x2((float)(accentTabs.ActualWidth/capture.PixelWidth),0,0,(float)(accentTabs.ActualHeight/capture.PixelHeight),(float)origin.X,(float)origin.Y));
            // Compile the small GPU lens and allocate its reusable surface while
            // idle, so the first pointer interaction doesn't pay that cost.
            if(!opticalMoving&&movingLens.Background is PlayerGlassBrush warm)opticalSource.Paint(warm,opticalPosition.X,opticalPosition.Y,LensWidth,TabHeight,LensRadius,Vector2.One);
            if(opticalMoving)PaintMovingFrame();StartupTrace.Mark("dock-glyphs-ready");
        }
        catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException){StartupTrace.Mark("dock-chrome-failed",new{error=ex.Message});}
        finally{chromeBusy=false;if(chromePending){chromePending=false;QueueChromeCapture();}}
    }
    internal async Task<object> CheckReferenceQaAsync(Func<FrameworkElement,FrameworkElement,bool,Rect?> contour)
    {
        if(!StartupTrace.LocalQa)throw new InvalidOperationException("Local diagnostics only");
        var previous=active;SetSelection(1,false);UpdateLayout();await CaptureChromeAsync();
        for(var wait=0;wait<100&&(chromeBusy||chromeCaptureQa==null);wait++)await Task.Delay(20);
        if(chromeCaptureQa==null||opticalSource==null)throw new InvalidOperationException("Dock glyph atlas unavailable");
        StartPressResponse(true);await Task.Delay(330);SampleMotion();
        var held=opticalScale;
        if(held.X<.88||held.X>.92||held.Y<1.23||held.Y>1.27)throw new InvalidOperationException("Mouse held deformation outside calibrated bounds");
        var centre=await opticalSource.CheckGlyphOpticsQaAsync(opticalPosition.X,opticalPosition.Y,LensWidth,TabHeight,LensRadius,held,false);
        var edge=await opticalSource.CheckGlyphOpticsQaAsync(TabInset+TabStep+TabWidth/2,LensTop,LensWidth,TabHeight,LensRadius,Vector2.One,true);
        StartPressResponse(false);await Task.Delay(450);SetSelection(previous,false);UpdateLayout();await Task.Delay(100);
        var travelMax=Enumerable.Range(0,(int)NavigationLensMotion.MoveMilliseconds).Select(ms=>NavigationLensMotion.Sample(ms,new(LensLeft,LensTop),new(LensLeft+TabStep,LensTop),1,LensWidth,Vector2.One).Scale.X).Max();
        if(travelMax<1.32||travelMax>1.65)throw new InvalidOperationException("Travel stretch is missing or excessive: "+travelMax);
        var ratio=DockWidth/DockHeight;if(Math.Abs(ratio-5.9)>.03)throw new InvalidOperationException("Dock reference proportion changed");
        var frames=Enumerable.Range(0,(int)NavigationLensMotion.MoveMilliseconds).Select(ms=>NavigationLensMotion.Sample(ms,new(LensLeft,LensTop),new(LensLeft+TabStep,LensTop),1,LensWidth,Vector2.One)).ToArray();
        var travelThin=frames.Min(x=>x.Scale.Y);var compression=frames.Skip(140).OrderBy(x=>x.Scale.X).First();
        if(travelThin>.87||compression.Scale.X>.94||compression.Scale.Y<1.04)throw new InvalidOperationException("Lens stretch/thinning or landing compression is missing");
        return new{width=DockWidth,height=DockHeight,ratio,travelMax,travelThin,landingX=compression.Scale.X,landingY=compression.Scale.Y,icon=32,label=15,heldX=held.X,heldY=held.Y,centre,edge,geometry=CheckRestingGeometry(contour)};
    }
}
