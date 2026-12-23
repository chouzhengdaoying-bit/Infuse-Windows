using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using System.Runtime.InteropServices;
namespace Luma.App;

public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    private readonly Grid shell = new(), pageHost = new();
    private readonly HashSet<uint> activePointers=[];
    private DateTimeOffset lastUiInput;
    private readonly Border floatingNav = new();
    private GlassNavigation? glassNavigation;
    private LibraryGlassBackdrop? libraryGlass;
    private DetailGlassBackdrop? detailGlass;
    private FrameworkElement? libraryGlassSource;
    private readonly IMediaRepository repository;
    private readonly IPlayerController player = new MpvPlayerController();
    private readonly UiPreferences preferences;
    private readonly string preferencesPath;
    private readonly UiPreferenceWriter preferenceWriter;
    private IReadOnlyList<MediaItem> items = [];
    private IReadOnlyList<MediaSource> sources = [];
    private string route = "Home", query = "";
    private MediaItem? selected;
    private Grid? overlay;
    private Border? toast;
    private DispatcherTimer? toastTimer;
    private CancellationTokenSource? scanCancellation;
    private bool initialized,libraryReady;
    private static string Orange = "#FF8000";
    private const string Ink = "#111111", Gray = "#8B8B90";
    private static Action<Exception>? uiErrorHandler;
    private readonly Windows.UI.ViewManagement.UISettings systemUi = new();
    private double PageWidth => shell.ActualWidth > 0 ? shell.ActualWidth : 1280;
    public MainWindow()
    {
        StartupTrace.Mark("window-start");
        LocalVideoArtworkCache.Shared.FrameProcessor=VideoArtworkFrame.ProcessAsync;
        uiErrorHandler = ShowError;
        Application.Current.Resources["SurfaceButton"] = UiStyles.Surface("Button");
        Application.Current.Resources["SurfaceToggle"] = UiStyles.Surface("ToggleButton");
        Application.Current.Resources["OverlayCornerRadius"] = new CornerRadius(22);
        Application.Current.Resources["ContentControlThemeFontFamily"] = UiTheme.TextFont;
        Title = "Winfuse";
        var icon = Path.Combine(AppContext.BaseDirectory,"Assets","Winfuse.ico");
        if(File.Exists(icon))AppWindow.SetIcon(icon);
        var dpiScale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min((int)(1300 * dpiScale), workArea.Width - 40), Math.Min((int)(920 * dpiScale), workArea.Height - 40)));
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.PreferredMinimumWidth = Math.Min((int)(900 * dpiScale),workArea.Width-40); presenter.PreferredMinimumHeight = Math.Min((int)(640 * dpiScale),workArea.Height-40);
        AppWindow.Move(new Windows.Graphics.PointInt32(workArea.X+Math.Max(0,(workArea.Width-AppWindow.Size.Width)/2),workArea.Y+Math.Max(0,(workArea.Height-AppWindow.Size.Height)/2)));
        ConnectedPlaybackAdapter(true);UiCanvasDevice.Select(connectedPlaybackAdapter);
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luma");
        repository = new SqliteMediaRepository(Path.Combine(data, "library.db"));
        preferencesPath = Path.Combine(data, "ui-preferences.json"); preferences = UiPreferences.Load(preferencesPath);
        preferenceWriter=new(preferencesPath,error=>DispatcherQueue.TryEnqueue(()=>{if(!shutdownRunning)ShowError(error);else StartupTrace.Mark("preferences-write-failed");}));
        ApplyInterfaceLanguage();
        preferences.UseOriginalLanguageDefaults();
        preferences.UseAutomaticEnhancementDefaults();
        ImportEnvironmentCredential();
        ApplyTheme(); ApplyAccent();
        systemUi.ColorValuesChanged += OnSystemColorsChanged;
        shell.Background = Brush("#FAFAFA");
        shell.Children.Add(pageHost); BuildNavigation(); shell.Children.Add(floatingNav); Content = shell;
        BuildHdrCaption();
        UiTheme.GlassHostCreated+=RegisterLibraryGlass;
        ApplyTheme();SyncWindowChrome();
        shell.Loaded += async (_, _) => { if (!initialized) { initialized = true; await InitializeAsync(); } };
        shell.PreviewKeyDown += OnKeyDown;
        shell.PreviewKeyUp += OnPlayerKeyUp;
        ControlFeedback.Install(shell);
        RegisterShortcuts();
        shell.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler(OnNavigationPointerPressed),true);
        shell.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,args)=>{activePointers.Add(args.Pointer.PointerId);lastUiInput=DateTimeOffset.UtcNow;}),true);
        void EndPointer(object sender,PointerRoutedEventArgs args){activePointers.Remove(args.Pointer.PointerId);lastUiInput=DateTimeOffset.UtcNow;}
        shell.AddHandler(UIElement.PointerReleasedEvent,new PointerEventHandler(EndPointer),true);
        shell.AddHandler(UIElement.PointerCanceledEvent,new PointerEventHandler(EndPointer),true);
        shell.AddHandler(UIElement.PointerCaptureLostEvent,new PointerEventHandler(EndPointer),true);
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,".input-qa")))InputSurfaceAudit.Attach(shell,()=>!sceneSlide.IsCompleted||glassNavigation?.IsOpticalMoving==true||openingPlayer||closingPlayer);
        Activated += async (_,args) =>
        {
            windowIsActive=args.WindowActivationState!=WindowActivationState.Deactivated;
            if(!windowIsActive){activePointers.Clear();ControlFeedback.CancelAll();await CancelSeekKeyAsync();}
            else
            {
                RestorePlaybackFocus();
                // The root activates before WinUI restores the native Popup's
                // focus scope. Retry after that restoration, or the first
                // transport key can land on an unfocused root window.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,RestorePlaybackFocus);
                await CheckLibraryPresenceAsync();
            }
        };
        player.Changed += (_, _) => QueuePlayerUpdate();
        shell.SizeChanged += (_,_) => {PositionNavigation();ResizeVideo();};
        AppWindow.Changed += (_,_) => {QueueWindowWorkAreaFit();QueueWindowChromeSync();};
        AppWindow.Closing += OnAppWindowClosing;
        Closed += (_,args)=>
        {
            if(!allowWindowClose)
            {
                // WinUI raises this before destroying the HWND. Defer the
                // actual close so async cleanup retains its dispatcher.
                args.Handled=true;DispatcherQueue.TryEnqueue(()=>_ =ShutdownAsync());return;
            }
            systemUi.ColorValuesChanged-=OnSystemColorsChanged;
        };
        StartupTrace.Mark("window-built");
    }
    private void OnSystemColorsChanged(Windows.UI.ViewManagement.UISettings sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if(shutdownRunning)return;
        var accent=PreferredAccent();
        if(UiTheme.Dark==PreferDarkTheme()&&Orange==$"#{accent.R:X2}{accent.G:X2}{accent.B:X2}")return;
        InvalidateNavigationPages();ApplyTheme();ApplyAccent();glassNavigation?.RefreshMaterial(Orange);RefreshAppearance();
    });
    private bool PreferDarkTheme()
    {
        var appearance=preferences.GetChoice("外观","自动");
        if(appearance!="自动")return appearance=="深色";
        var background=systemUi.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        return background.R+background.G+background.B<384;
    }
    private Color PreferredAccent()=>preferences.GetChoice("强调色","橙色")=="跟随系统"
        ?systemUi.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent):Color.FromArgb(255,255,128,0);
    private void ApplyTheme()
    {
        UiTheme.Dark=PreferDarkTheme();
        PlayerPalette.Update(UiTheme.Dark,PreferredAccent());
        if(playerOverlay!=null)
        {
            foreach(var target in playerGlassBrushes)
                if(target.Brush.TryGetTarget(out var glass))glass.SetStrength(PlayerGlassStrength);
            hdrSceneDirty=true;
        }
        Application.Current.Resources["ControlFeedbackBrush"]=UiTheme.Raw(UiTheme.Dark?"#18FFFFFF":"#12000000");
        ControlFeedback.MotionAllowed=preferences.GetToggle("页面切换动画",true)&&systemUi.AnimationsEnabled;
        UiTheme.ConfigureGlass(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Compositor,PlayerGlassStrength);
        shell.RequestedTheme=UiTheme.Dark?ElementTheme.Dark:ElementTheme.Light;
        GlassRimBrush.RefreshDevice();
        shell.Background=Brush("#FAFAFA");
        ApplyNativeCaptionTheme();
        shell.Resources["ContentControlThemeFontFamily"]=UiTheme.TextFont;
    }
    private void ApplyAccent()
    {
        var c=PreferredAccent();
        PlayerPalette.Update(UiTheme.Dark,c);
        Orange = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        Application.Current.Resources["SystemAccentColor"] = c;
        Application.Current.Resources["SystemControlHighlightAccentBrush"] = new SolidColorBrush(c);
        shell.Resources["SystemAccentColor"] = c;
        foreach (var shade in new[] {"Light1","Light2","Light3","Dark1","Dark2","Dark3"})
        { Application.Current.Resources["SystemAccentColor"+shade]=c; shell.Resources["SystemAccentColor"+shade]=c; }
        foreach (var key in new[] {"AccentFillColorDefaultBrush","AccentTextFillColorPrimaryBrush","SystemControlForegroundAccentBrush"})
        { Application.Current.Resources[key]=new SolidColorBrush(c); shell.Resources[key]=new SolidColorBrush(c); }
    }
    private void RefreshAppearance()
    { if (playerOverlay != null) return; CloseOverlay(); if (selected != null) RedrawCurrentDetail(items.FirstOrDefault(x=>x.Id==selected.Id)??selected); else DrawPage(); }
    private static SolidColorBrush Brush(string hex) => UiTheme.Brush(hex);
    private static TextBlock Text(string value, double size = 15, bool bold = false, string color = Ink) => UiTheme.Label(value,size,bold,color);
    private static TextBlock TextRaw(string value, double size = 15, bool bold = false, string color = Ink) => UiTheme.RawLabel(value,size,bold,color);
    private static StackPanel Row(double spacing = 12) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };
    private static GridView CatalogGrid() => new() { SelectionMode=ListViewSelectionMode.None,IsItemClickEnabled=false,ItemContainerStyle=(Style)Application.Current.Resources["CatalogItem"] };
    private static Button Button(UIElement content, Action action, string name, string background = "#FFFFFF", double radius = 22,bool focusRim=true)
    {
        var b = new Button { Content = content, Background = Brush(background), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(radius), Padding = new Thickness(0), Style = (Style)Application.Current.Resources["SurfaceButton"] };
        AutomationProperties.SetName(b, UiStrings.Get(name)); b.FontFamily=UiTheme.TextFont;b.UseSystemFocusVisuals=false;if(focusRim)UiTheme.KeyboardFocus(b);
        b.Click += (_, _) => { var previous=invokedMotionOrigin;invokedMotionOrigin=CaptureMotionOrigin(b);try { action(); } catch(Exception ex) { uiErrorHandler?.Invoke(ex); } finally{invokedMotionOrigin=previous;} }; return b;
    }
    private static Button Action(string label, Action action, string? name = null, string color = Ink, string background = "#EEEEEF")
    { var b = Button(Text(label, 16, false, color), action, name ?? label, background); b.Padding = new Thickness(18, 10, 18, 10); return b; }
    private static Button DismissTarget(Action action,string name)
    {
        if(!Application.Current.Resources.ContainsKey("DismissHitTargetStyle"))Application.Current.Resources["DismissHitTargetStyle"]=UiStyles.Surface("Button",feedback:false);
        var target=Button(new Grid(),action,name,"#00000000",0,focusRim:false);
        target.Name="DismissHitTarget";target.Style=(Style)Application.Current.Resources["DismissHitTargetStyle"];
        target.IsTabStop=false;target.HorizontalAlignment=HorizontalAlignment.Stretch;target.VerticalAlignment=VerticalAlignment.Stretch;
        ControlFeedback.Exclude(target);return target;
    }
    private static Button IconButton(string icon, Action action, string name, double size = 42, string color = Ink, string background = "#EEEEEF")
    { var b = Button(UiIcons.Draw(icon, size * .53, color), action, name, background, size / 2); b.Width = size; b.Height = size; return b; }
    private static Border Rounded(UIElement child, double radius = 16, string background = "#EEEEEF") => new() { Child = child, CornerRadius = new CornerRadius(radius), Background = Brush(background) };
    private static Image Art(MediaItem item, bool landscape = false, bool conceal = false, bool episodeStill = false,bool priority=true)
    {
        var path=landscape?(episodeStill&&item.Still!=null?item.Still:item.Backdrop??item.Poster):item.Poster;
        var fallback=path==null;path??=Path.Combine(AppContext.BaseDirectory,"Assets",landscape?"local-wide.jpg":"local.jpg");
        var image=new Image { Source = ArtworkImages.Get(path,conceal?640:landscape?2048:360,priority,blurred:conceal), Stretch = Stretch.UniformToFill };
        if(fallback&&!item.IsDemo)
        {
            var placeholder=image.Source;var loading=false;
            async void LoadFrame(object sender,RoutedEventArgs args)
            {
                if(loading||!ReferenceEquals(image.Source,placeholder))return;loading=true;
                try
                {
                    var frame=await LocalVideoArtworkCache.Shared.ResolveAsync(item);
                    if(frame!=null&&image.IsLoaded&&ReferenceEquals(image.Source,placeholder))
                    {image.Source=ArtworkImages.Get(frame,conceal?640:landscape?2048:360,priority,blurred:conceal);image.Loaded-=LoadFrame;}
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException or ArgumentException)
                {StartupTrace.Mark("local-video-artwork-unavailable",new{error=ex.GetType().Name});}
                finally{loading=false;}
            }
            image.Loaded+=LoadFrame;
        }
        return image;
    }
    private static void Shadow(FrameworkElement element, double depth = 16)
    { element.Shadow = new ThemeShadow(); element.Translation = new System.Numerics.Vector3(0, 0, (float)depth); }
    private void SavePreferences() { InvalidateNavigationPages();ControlFeedback.MotionAllowed=preferences.GetToggle("页面切换动画",true)&&systemUi.AnimationsEnabled;if(!StartupTrace.LocalQa)preferenceWriter.Enqueue(System.Text.Json.JsonSerializer.Serialize(preferences,new System.Text.Json.JsonSerializerOptions{WriteIndented=true})); }
    private async Task InitializeAsync()
    {
        StartupTrace.Mark("library-start");
        try {
            if(preferences.GetChoice("other-category-version","0")!="1"){if(!preferences.HomeSections.Contains("Other"))preferences.HomeSections.Add("Other");preferences.Choices["other-category-version"]="1";}
            await repository.InitializeAsync();
            await repository.RemoveDemoItemsAsync();
            await ReloadAsync();SavePreferences();Navigate("Home", false);libraryReady=true;
            StartupTrace.Mark("home-built");
            StartAnimationEnvironment();
            StartHdrScene();
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".poster-rounded-qa")))
            { _=RunLocalQaAndExitAsync(RunPosterRoundedQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-motion-qa")))
            { _=RunLocalQaAndExitAsync(RunHdrMotionQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".preview-speed-qa")))
            { _=RunLocalQaAndExitAsync(RunPreviewSpeedQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".resource-qa")))
            { _=RunLocalQaAndExitAsync(RunResourceQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".presentation-clock-qa")))
            { _=RunLocalQaAndExitAsync(RunPresentationClockQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".priority-soak-qa")))
            { _=RunLocalQaAndExitAsync(RunPrioritySoakQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-input-qa")))
            { _=RunLocalQaAndExitAsync(RunHdrInputQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-dialog-qa")))
            { _=RunLocalQaAndExitAsync(RunHdrDialogQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".scene-recovery-qa")))
            { _=RunLocalQaAndExitAsync(RunSceneRecoveryQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".open-cancellation-qa")))
            { _=RunLocalQaAndExitAsync(RunOpenCancellationQaAsync);return; }
            if(HdrSceneRequested&&File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-whole-app-qa")))
            { _=RunLocalQaAndExitAsync(RunHdrWholeAppQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".display-color-qa")))
            { _=RunLocalQaAndExitAsync(RunDisplayColorQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".hdr-ui-qa")))
            { _=RunLocalQaAndExitAsync(RunHdrUiQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".plain-playback-qa")))
            { _=RunPlainPlaybackQaAsync();return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".interaction-qa")))
            { _=RunLocalQaAndExitAsync(RunInteractionQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".settings-resume-qa")))
            { _=RunLocalQaAndExitAsync(RunSettingsResumeQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".display-switch-qa")))
            { _=RunLocalQaAndExitAsync(RunDisplaySwitchQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".full-regression-qa")))
            { _=RunLocalQaAndExitAsync(RunFullRegressionQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".glass-coverage-qa")))
            { _=RunLocalQaAndExitAsync(RunGlassCoverageQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".playback-lifecycle-qa")))
            { _=RunLocalQaAndExitAsync(RunPlaybackLifecycleQaAsync);return; }
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".animation-qa")))
            { _=RunLocalQaAndExitAsync(RunAnimationQaAsync);return; }
            playerPreparation=PrepareNativePlayerAsync();
            if(StartupTrace.LocalQa&&File.Exists(Path.Combine(AppContext.BaseDirectory,".metadata-settings-manual-qa")))
            {settingsCategory="元数据和封面";Navigate("Settings",false);return;}
            _=WarmLibraryArtworkAsync();
            await OpenCommandLineFileAsync();
            if(!StartupTrace.LocalQa) _ = RefreshMetadataAsync(preferences.GetChoice("metadata-version","0")!="4",preferences.GetToggle("自动下载元数据",true));
        } catch (Exception ex) { ShowError(ex); }
    }
    private async Task ReloadAsync()
    {
        InvalidateNavigationPages();
        var recordsTask=Task.Run(()=>repository.GetAllAsync());var sourcesTask=Task.Run(()=>repository.GetSourcesAsync());
        await Task.WhenAll(recordsTask,sourcesTask);var records=await recordsTask;sources=await sourcesTask;
        items=await Task.Run(()=>records.Where(x=>!x.Unavailable&&MediaAvailability.LocalExists(x)!=false).ToArray());
    }
    private void BuildNavigation()
    {
        glassNavigation=new GlassNavigation(shell,Orange);glassNavigation.Navigated+=NavigateFromDock;
        glassNavigation.GeometryChanged+=()=>{hdrSceneDirty=true;libraryGlass?.Paint();};
        floatingNav.Child=glassNavigation;floatingNav.HorizontalAlignment=HorizontalAlignment.Left;floatingNav.VerticalAlignment=VerticalAlignment.Top;
        floatingNav.CornerRadius=new CornerRadius(0);floatingNav.UseLayoutRounding=false;
        floatingNav.Loaded+=(_,_)=>PositionNavigation();
    }
    private void NavigateFromDock(string destination)
    {
        if(shutdownRunning||destination==route&&selected==null&&currentSourceId==null&&overlay==null)return;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        Navigate(destination);
        StartupTrace.RecordDuration("dock-page-switch",clock.Elapsed.TotalMilliseconds);
    }
    private void PositionNavigation()
    {
        if(shell.ActualWidth==0||shell.ActualHeight==0)return;
        floatingNav.Margin=new Thickness(Math.Max(8,(shell.ActualWidth-GlassNavigation.DockWidth)/2),Math.Max(8,shell.ActualHeight-GlassNavigation.DockHeight-16),0,0);
    }
    private void Navigate(string destination, bool remember = true)
    {
        if(remember&&(destination!=route||selected!=null||currentSourceId!=null))RememberNavigation();
        if(destination!="Files"&&selectingFiles){selectedSources.Clear();selectingFiles=false;InvalidateNavigationPages();}
        route=destination;selected=null;currentSourceId=null;CloseOverlay();DrawPage();
    }
    private void GoBack()
    { if(overlay!=null){CloseOverlay();return;} if(history.Back(CurrentLocation(),out var previous))SwitchScene(()=>RestoreLocation(previous),false); }
    private void DrawPage()
    {
        if(!buildingScene)CancelSceneSlide();
        if(renderedLibraryRoute!=route)CacheNavigationPage();
        if(mediaPreparationId!=null)
        {
            CancelMediaPreparation();
            var pending=playerPreparation;
            playerPreparation=ReleasePreparedMediaAsync(pending);
        }
        CacheDetailForReturn();cachedDetailPage=null;cachedDetailId=null;refreshCachedDetail=null;detailRenderedItem=null;rebindDetailGlass=null;
        libraryGlass?.Dispose();libraryGlass=null;libraryGlassSource=null;
        detailGlass?.Dispose();detailGlass=null;
        if(playerOverlay==null)ReleaseSeekPreview();
        pageHost.Children.Clear(); floatingNav.Visibility = route == "Add Source" ? Visibility.Collapsed : Visibility.Visible;
        glassNavigation?.Select(route=="SearchBrowse"?"Search":route);
        if(!RestoreNavigationPage())switch (route) {
            case "Home": DrawHome(); break; case "Files": if(currentSourceId!=null&&sources.FirstOrDefault(x=>x.Id==currentSourceId) is {} source)ShowSource(source);else DrawFiles(); break; case "Settings": DrawSettings(); break;
            case "Add Source": DrawAddSource(); break; case "Search": DrawSearch(); break; case "SearchBrowse": DrawSearchBrowse();break; default: DrawLibraryPage(); break;
        }
        renderedLibraryRoute=currentSourceId==null&&route is "Home" or "Files" or "Search" or "Settings"?route:null;
        renderedNavigationRevision=navigationWarmRevision;renderedSettingsCategory=settingsCategory;renderedSettingsCollapsed=settingsCollapsed;
        if(libraryGlassSource!=null&&glassNavigation!=null)
        {
            libraryGlass=new LibraryGlassBackdrop(libraryGlassSource,glassNavigation.GlassHosts){Dock=glassNavigation,CaptureDeferred=()=>!sceneSlide.IsCompleted||closingPlayer};
            libraryGlass.DockCaptured+=glassNavigation.SetBackdrop;
            foreach(var (host,brush) in UiTheme.LoadedGlassHosts)libraryGlass.Add(host,brush);
        }
        if(route=="Home")_ = WarmNavigationPagesAsync();
    }
    private void RegisterLibraryGlass(FrameworkElement host,PlayerGlassBrush brush)
    {
        if(!host.IsLoaded)return;
        if(playerGlassBrushes.Any(item=>item.Host.TryGetTarget(out var target)&&ReferenceEquals(target,host)))
        {return;}
        if(playerOverlay!=null)
        {
            for(DependencyObject? parent=host;parent!=null;parent=VisualTreeHelper.GetParent(parent))
                if(ReferenceEquals(parent,playerOverlay))
                {
                    playerGlassBrushes.Add((new(brush),new(host)));UpdateGlassGeometry();return;
                }
        }
        libraryGlass?.Add(host,brush);
    }
    private StackPanel PageBody(string title, FrameworkElement? actions = null, bool rawTitle=false)
    {
        var body = new StackPanel { Spacing = 28, Margin = new Thickness(24, 46, 24, 118) };
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); header.Children.Add(TextRaw(rawTitle?title:UiStrings.Get(title), 36, true));
        body.Children.Add(header);
        var scroller=new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        libraryGlassSource=scroller;pageHost.Children.Add(scroller);
        if(actions!=null){actions.HorizontalAlignment=HorizontalAlignment.Right;actions.VerticalAlignment=VerticalAlignment.Top;actions.Margin=new Thickness(0,46,24,0);pageHost.Children.Add(actions);}
        return body;
    }
    private Border ActionPill(params Button[] buttons)
    {
        var row = Row(6); row.Padding = new Thickness(8, 5, 8, 5); foreach (var b in buttons) { b.Background = UiTheme.Raw("#00000000"); row.Children.Add(b); }
        var pill = Rounded(row, 28, "#F2F2F3"); pill.Background=UiTheme.Glass();UiTheme.TrackGlass(pill);if(pill.Background is PlayerGlassBrush glass)pill.SizeChanged+=(_,_)=>glass.SetGeometry(pill.ActualWidth,pill.ActualHeight,28);UiTheme.GlassRim(pill,.7);return pill;
    }
    private void DrawHome()
    {
        visibleArtworkWarmCount=visibleArtworkWarmScheduled=0;
        var controls = ActionPill(IconButton("sort", ShowHomeOptions, "主页选项", 38), IconButton("refresh", () => _ = RefreshLibraryAsync(), "刷新媒体库", 38));
        var body = PageBody("主屏幕", controls);
        foreach (var section in preferences.HomeSections) AddSection(SectionTitle(section), Filter(section), section, body);
        if (preferences.HomeSections.Count == 0) body.Children.Add(Action("编辑主页", ShowHomeEditor, color: Orange));
    }
    private string SectionTitle(string key)=>preferences.SectionNames.TryGetValue(key,out var custom)&&custom!=key?custom:HomeSectionTitle(key);
    private static string HomeSectionTitle(string key)=>UiStrings.Get(key switch {
        "Movies"=>"电影","TV Shows"=>"电视剧","Other"=>"其他","Favorites"=>"收藏夹","Watching"=>"正在观看","Recent"=>"最近添加","Unwatched"=>"未观看的","Daily"=>"每日精选","Collections"=>"系列","Playlists"=>"播放列表",_=>"媒体库"});
    private IEnumerable<MediaItem> Filter(string section) => section switch {
        "Movies" => SeriesItems(items.Where(x => x.HasMetadata && x.Kind == MediaKind.Movie)), "TV Shows" => SeriesItems(items.Where(x => x.HasMetadata && x.Kind == MediaKind.Episode)),
        "Other" => items.Where(x=>!x.HasMetadata),
        "Favorites" => SeriesItems(items.Where(x => x.Favorite)), "Watching" => items.Where(x => (x.PositionSeconds > 0 || preferences.Watchlist.Contains(x.Id)) && !x.Watched),
        "Unwatched" => SeriesItems(items.Where(x => !x.Watched)), "Recent" => SeriesItems(items.OrderByDescending(x => x.AddedAt)),
        "Daily" => SeriesItems(items.Where(x=>x.HasMetadata&&(preferences.GetChoice("每日精选","电影与电视剧")=="电影与电视剧"||x.Kind==(preferences.GetChoice("每日精选","电影与电视剧")=="电影"?MediaKind.Movie:MediaKind.Episode))).OrderBy(x => (x.Id + DateTime.Today.ToString("yyyyMMdd")).GetHashCode()).Take(8)),
        "Collections" => SeriesItems(items.Where(x => !string.IsNullOrEmpty(CollectionOf(x)))), "Playlists" => items.Where(x => preferences.Playlists.Values.Any(list=>list.Contains(x.Id))), _ => SeriesItems(items)
    };
    private IEnumerable<MediaItem> SeriesItems(IEnumerable<MediaItem> media)
    { var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var item in media.OrderByDescending(x=>x.Technical?.Height??0).ThenByDescending(x=>x.FileSize)){if(!item.HasMetadata){yield return item;continue;}var key=item.Kind==MediaKind.Episode?"tv:"+(item.TmdbId?.ToString()??item.Title):"movie:"+(item.TmdbId?.ToString()??(item.OriginalTitle??item.Title)+item.Year);if(item.Kind==MediaKind.Movie&&!preferences.GetToggle("电影多版本合并",true)||seen.Add(key))yield return item;} }
    private IEnumerable<MediaItem> Sorted(IEnumerable<MediaItem> media) => preferences.GetChoice("排列顺序", "标题") switch
    { "年份" => media.OrderByDescending(x => x.Year), "添加时间" => media.OrderByDescending(x => x.AddedAt), _ => media.OrderBy(x => x.Title) };
    private void AddSection(string title, IEnumerable<MediaItem> media, string destination, StackPanel target)
    {
        var section = new StackPanel { Spacing = 14 }; var heading = new Grid();
        heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(TextRaw(title, 23, true)); var all = Action("查看全部", () => Navigate(destination), color: Orange, background: "#FAFAFA"); all.Padding = new Thickness(8, 4, 0, 4); Grid.SetColumn(all, 1); heading.Children.Add(all); section.Children.Add(heading);
        var row = Row(22); var list = (destination is "Daily" or "Recent" ? media : Sorted(media)).Take(30).ToList(); foreach (var item in list) row.Children.Add(Card(item));
        if (list.Count == 0) section.Children.Add(Text("暂无影片", 15, color: Gray));
        else section.Children.Add(new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 0, 8) });
        target.Children.Add(section);
    }
    private Button Card(MediaItem item)
    {
        var width = Math.Clamp(PageWidth * .103, 122, 168);
        var stack = new StackPanel { Width = width, Spacing = 5 };
        // The poster and its status marker must share the same outer clip.
        // Rounding only the image leaves a square marker above its corner.
        var image = new Grid { Name="PosterArtwork",Width = width, Height = width * 1.5,CornerRadius=new(17),Background=Brush("#EEEEEF") };
        image.Children.Add(Art(item));if(UiTheme.Dark)image.Children.Add(new Border{Name="PosterContour",BorderBrush=UiTheme.Raw("#B0383838"),BorderThickness=new(.75),CornerRadius=new(17),IsHitTestVisible=false});Shadow(image,12);
        var series = item.HasMetadata&&item.Kind == MediaKind.Episode ? items.Where(x => x.HasMetadata&&x.Kind == MediaKind.Episode && x.Title == item.Title).ToList() : [item];
        if (preferences.GetChoice("观看状态指示器", "开启") != "关闭" && series.Any(x => !x.Watched)) image.Children.Add(CornerMarker()); stack.Children.Add(image);
        if (preferences.GetToggle("显示海报片名", true)) {
            var title = TextRaw(preferences.GetToggle("显示文件名", false) && !item.IsDemo ? Path.GetFileName(item.Path) : item.Title, 15, true);
            title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis; stack.Children.Add(title);
            stack.Children.Add(Text(!item.HasMetadata?"其他":item.Kind == MediaKind.Episode ? UiStrings.Format($"{series.Select(x => x.Season).Distinct().Count()} 季") : item.Year?.ToString() ?? "本地视频", 14, color: Gray));
        }
        var b = Button(stack, () => OpenDetail(item.HasMetadata&&item.Kind==MediaKind.Episode&&preferences.GetToggle("自动选择下一集",true)?ResumeEpisode(item):item), UiStrings.Format($"{item.Title}，查看详情"), "#FAFAFA", 0);
        // Artwork already supplies its surface and rounded contour. Hover must
        // not paint a square sheet behind its caption; press motion and native
        // keyboard focus remain attached to the actual button.
        if(!Application.Current.Resources.ContainsKey("ArtworkButton"))Application.Current.Resources["ArtworkButton"]=UiStyles.Surface("Button",feedback:false);
        b.Style=(Style)Application.Current.Resources["ArtworkButton"];b.Background=UiTheme.Raw("#00000000");
        void Warm(){WarmDetailArtwork(item.HasMetadata&&item.Kind==MediaKind.Episode&&preferences.GetToggle("自动选择下一集",true)?ResumeEpisode(item):item);}
        b.PointerEntered+=(_,_)=>Warm();b.GotFocus+=(_,_)=>Warm();
        b.Loaded+=async (_,_)=>{try{await WarmVisibleArtworkAsync(b,item.HasMetadata&&item.Kind==MediaKind.Episode&&preferences.GetToggle("自动选择下一集",true)?ResumeEpisode(item):item);}catch(OperationCanceledException){}catch(System.Runtime.InteropServices.COMException){}};
        var toggleWatch=AwaitUiAction(()=>UpdateItemAsync(item.Id,x=>x with { Watched = !x.Watched }));
        var toggleFavorite=AwaitUiAction(()=>UpdateItemAsync(item.Id,x=>x with { Favorite = !x.Favorite }));
        GlassContextMenu(b,()=>[
            ("play","播放",AwaitUiAction(()=>OpenPlayerAsync(item.HasMetadata&&item.Kind==MediaKind.Episode?ResumeEpisode(item):item))),
            ("sync","循环播放",AwaitUiAction(async ()=>{preferences.Toggles["循环播放"]=true;SavePreferences();await OpenPlayerAsync(item.HasMetadata&&item.Kind==MediaKind.Episode?ResumeEpisode(item):item);})),
            ("trailer","预告片",()=>ShowTrailer(item)),
            ("star","评分",()=>_ = RateAsync(item,false)),
            ("share","分享",()=>_ = ShareMediaAsync(item)),
            ("pencil","编辑元数据",()=>_ = EditMetadataAsync(item,false)),
            ("eye",item.Watched?"标记未观看":"标记已观看",toggleWatch),
            ("bookmark",preferences.Watchlist.Contains(item.Id)?"移出正在观看列表":"加入到正在观看列表",()=>{if(!preferences.Watchlist.Remove(item.Id))preferences.Watchlist.Add(item.Id);SavePreferences();DrawPage();}),
            ("playlist","播放列表",()=>_ = AssignGroupAsync(item,true)),
            ("versions","系列",()=>_ = AssignGroupAsync(item,false)),
            ("star",item.Favorite?"移出收藏夹":"加入收藏夹",toggleFavorite)]);return b;
    }
    private static UIElement CornerMarker()
    {
        // The owning artwork surface clips both the image and this fold.
        var geometry=new PathGeometry();var figure=new PathFigure{StartPoint=new Point(0,0),IsClosed=true};
        figure.Segments.Add(new LineSegment{Point=new Point(26,0)});
        figure.Segments.Add(new LineSegment{Point=new Point(26,26)});geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path{Name="UnwatchedCornerMarker",Data=geometry,Fill=Brush(Orange),Width=26,Height=26,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
    }
    private void DrawLibraryPage()
    {
        if(route is "Collections" or "Playlists"){DrawNamedGroups(route=="Playlists");return;}
        var title = SectionTitle(route);
        var controls = Row(10); controls.Children.Add(IconButton("back", GoBack, "返回")); controls.Children.Add(IconButton("sort", ShowSortMenu, "排列顺序"));
        var body = PageBody(title, controls, rawTitle: true); var grid = CatalogGrid();
        foreach (var item in Sorted(Filter(route))) { var b = Card(item); b.Margin = new Thickness(0, 0, 18, 24); grid.Items.Add(b); }
        body.Children.Add(grid); if (grid.Items.Count == 0) body.Children.Add(Text("暂无影片", color: Gray));
    }
    private async Task UpdateItemAsync(string id,Func<MediaItem,MediaItem> update,bool detail=false)
    {
        var origin=pageHost.Children.FirstOrDefault();
        try
        {
            var value=await repository.UpdateExistingAsync(id,update,lifetime.Token);
            if(value==null)return;
            InvalidateNavigationPages();
            items=items.Select(x=>x.Id==id?value:x).ToArray();
            if(selected?.Id==id)selected=value;
            if(shutdownRunning||playerOverlay!=null||!ReferenceEquals(origin,pageHost.Children.FirstOrDefault()))return;
            if(detail&&selected?.Id==id)RedrawCurrentDetail(value);
            else if(selected==null)DrawPage();
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception ex){ShowError(ex);}
    }
    private void ShowHomeOptions() => ShowMenu([("pencil", "编辑主页", ShowHomeEditor), ("sort", "排列顺序", ShowSortMenu), ("library", "媒体库", () => Navigate("Library"))]);
    private void ShowSortMenu() => _ = ChooseAsync("排列顺序", ["标题", "年份", "添加时间"], DrawPage);
    private void GlassContextMenu(FrameworkElement host,Func<IEnumerable<(string Icon,string Label,Action Run)>> entries)
    {
        host.ContextRequested+=(_,args)=>
        {
            Point? position=args.TryGetPosition(shell,out var point)?point:null;
            ShowMenu(entries(),location:position);args.Handled=true;
        };
    }
    private void ShowMenu(IEnumerable<(string Icon, string Label, Action Run)> entries, double width = 286,Point? location=null)
    {
        CloseOverlay(); overlay = new Grid { Background = new SolidColorBrush(Color.FromArgb(65, 0, 0, 0)),TabFocusNavigation=Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle };
        overlay.Children.Add(DismissTarget(CloseOverlay,"关闭菜单"));
        var stack = new StackPanel { Padding = new Thickness(14, 12, 14, 12), Spacing = 2 };
        foreach (var (icon, label, run) in entries) {
            var row = new Grid { ColumnSpacing=16 };row.ColumnDefinitions.Add(new(){Width=new GridLength(24)});row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});var glyph=UiIcons.Draw(icon,24,Orange);glyph.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(glyph);var labelText=Text(label,19,true);labelText.TextWrapping=TextWrapping.Wrap;labelText.TextTrimming=TextTrimming.None;Grid.SetColumn(labelText,1);row.Children.Add(labelText);
            var b = Button(row, () => { CloseOverlay(); run(); }, label, radius: 12); b.Background = new SolidColorBrush(Colors.Transparent); b.Padding = new Thickness(12, 13, 10, 13); b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Left; stack.Children.Add(b);
        }
        var scroll=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollMode=ScrollMode.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,MaxHeight=Math.Max(120,shell.ActualHeight-112)};
        var surface = Rounded(scroll, 28); surface.Width = width; surface.HorizontalAlignment = HorizontalAlignment.Right; surface.VerticalAlignment = VerticalAlignment.Top; surface.Margin = new Thickness(0, 72, 22, 20);
        if(location is {} anchor)
        {
            surface.HorizontalAlignment=HorizontalAlignment.Left;
            surface.Margin=new(Math.Clamp(anchor.X,8,Math.Max(8,PageWidth-width-8)),Math.Clamp(anchor.Y,32,Math.Max(32,shell.ActualHeight-stack.Children.Count*61-36)),0,0);
        }
        surface.Background = UiTheme.Glass(panel:true);
        UiTheme.TrackGlass(surface);
        Shadow(surface,32);AnimatePlayerPopup(surface);overlay.Children.Add(surface);shell.Children.Add(overlay);FocusWhenLoaded((Button)stack.Children[0]);
    }
    private Action? overlayCloseAction;
    private void CloseOverlay() {if(overlayCloseAction is {} close){overlayCloseAction=null;close();return;}if (overlay != null) { shell.Children.Remove(overlay); overlay = null; } }
    private void Notify(string message)
    {
        DismissToast();
        var messageLabel=playerOverlay==null?Text(message,14):PlayerText(message,14);
        var messageContent=new Grid{Padding=new(20,14,20,14)};messageContent.Children.Add(messageLabel);
        toast=playerOverlay==null?Rounded(messageContent,18):PlayerGlass(messageContent,18,panel:true);
        toast.Name="NotificationGlass";
        if(playerOverlay==null){toast.Background=UiTheme.Glass(panel:true);UiTheme.TrackGlass(toast,interactive:false);}
        toast.IsHitTestVisible=false; toast.Padding = new Thickness(0); toast.MaxWidth = 620; toast.HorizontalAlignment = HorizontalAlignment.Center; toast.VerticalAlignment = VerticalAlignment.Bottom; toast.Margin = new Thickness(20, 0, 20, 104); Shadow(toast, 24);AnimatePlayerPopup(toast,fromOrigin:false);(playerOverlay??shell).Children.Add(toast);
        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) }; toastTimer.Tick += (_, _) => DismissToast(); toastTimer.Start();
    }
    private void DismissToast(){toastTimer?.Stop();if(toast?.Parent is Panel parent)parent.Children.Remove(toast);toast=null;}
    private void ShowError(Exception ex)
    {
        try { var log=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Luma","errors.log"); File.AppendAllText(log,DateTimeOffset.Now+" "+ex+Environment.NewLine); } catch (Exception loggingError) when (loggingError is IOException or UnauthorizedAccessException) { }
        Notify(UiStrings.Diagnostic(ex.Message));
    }
    private async Task NoticeAsync(string title, string message, bool rawMessage=false) => await ShowGlassDialogAsync(new ContentDialog { XamlRoot = shell.XamlRoot, RequestedTheme=shell.RequestedTheme, FontFamily=UiTheme.TextFont, Title = UiStrings.Get(title), Content = rawMessage?message:UiStrings.Diagnostic(message), CloseButtonText = UiStrings.Get("知道了") });
    private async Task ChooseAsync(string key, string[] choices, Action? updated = null, string? fallback = null)
    {
        var list = new ListView { ItemsSource = UiStrings.Choices(choices).ToArray(), SelectionMode = ListViewSelectionMode.Single, SelectedIndex = Array.IndexOf(choices,preferences.GetChoice(key, fallback ?? choices[0])) };
        var dialog = new ContentDialog { XamlRoot = shell.XamlRoot, RequestedTheme=shell.RequestedTheme, FontFamily=UiTheme.TextFont, Title = UiStrings.Get(key), Content = UiStrings.Content(list), PrimaryButtonText = UiStrings.Get("完成"), CloseButtonText = UiStrings.Get("取消"), DefaultButton = ContentDialogButton.Primary };
        if (await ShowGlassDialogAsync(dialog) == ContentDialogResult.Primary && list.SelectedIndex>=0) { preferences.Choices[key] = choices[list.SelectedIndex]; SavePreferences(); updated?.Invoke(); }
    }
}
