using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using System.Windows.Input;

namespace Luma.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<ContentDialog,Action> hdrDialogDismissals=[];
    private void HideGlassDialog(ContentDialog dialog)
    {if(hdrDialogDismissals.TryGetValue(dialog,out var close))close();else dialog.Hide();}
    private async Task<ContentDialogResult> ShowHdrDialogAsync(ContentDialog dialog)
    {
        if(hdrDialogDismissals.Count>0)throw new InvalidOperationException("A dialog is already open");
        var owner=playerOverlay??shell;var playing=playerOverlay!=null;
        var previous=FocusManager.GetFocusedElement(owner.XamlRoot) as Control;
        var hiddenChrome=playing&&playerChrome?.Visibility==Visibility.Visible?playerChrome:null;
        var completion=new TaskCompletionSource<ContentDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The video and its glass panel are separate layers. A transparent
        // hit target still blocks interaction without dimming the movie.
        var host=new Grid{Name="HdrDialogHost",Background=UiTheme.Raw(playing?"#00000000":"#33000000"),TabFocusNavigation=KeyboardNavigationMode.Cycle,RequestedTheme=playing?ElementTheme.Default:dialog.RequestedTheme};
        ControlFeedback.Install(host);
        var maximum=dialog.Resources.TryGetValue("ContentDialogMaxWidth",out var preferred)&&preferred is double requested?requested:620;
        var surface=new Grid{Width=Math.Min(Math.Max(280,PageWidth-48),maximum),MaxHeight=Math.Max(200,shell.ActualHeight-64),Padding=new(26),CornerRadius=new(28),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        surface.RowDefinitions.Add(new(){Height=GridLength.Auto});surface.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});surface.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var material=new PlayerGlassBrush(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Compositor,PlayerGlassStrength,panel:true);
        var glass=new Border{Name="WinfuseDialogGlass",Background=material,CornerRadius=new(28),IsHitTestVisible=false,Margin=new(-26)};Grid.SetRowSpan(glass,3);surface.Children.Add(glass);activeGlassDialogHost=glass;
        if(playing)RegisterPlayerGlass(glass,material,host);else UiTheme.TrackGlass(glass,material,inputHost:host);
        var title=new ContentPresenter{Content=dialog.Title is string heading?playing?PlayerTextRaw(heading,25):TextRaw(heading,25,true,Ink):dialog.Title,Margin=new(0,0,0,18)};surface.Children.Add(title);
        var original=dialog.Content;dialog.Content=null;
        bool NativeInput(object? node)=>node switch
        {
            PasswordBox or WebView2=>true,
            Panel panel=>panel.Children.Any(child=>NativeInput(child)),
            Border border=>NativeInput(border.Child),
            ContentControl control=>NativeInput(control.Content),_=>false
        };
        var nativeInput=NativeInput(original);Popup? nativePopup=null;
        var presenter=new ContentPresenter{Content=original is string text?playing?PlayerTextRaw(text,18):TextRaw(text,18,color:Ink):original};
        var scroll=new ScrollViewer{Content=presenter,MaxHeight=Math.Max(80,shell.ActualHeight-240),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(scroll,1);surface.Children.Add(scroll);
        var commands=new Grid{ColumnSpacing=12,Margin=new(0,24,0,0)};Grid.SetRow(commands,2);surface.Children.Add(commands);
        void Finish(ContentDialogResult result,ICommand? command=null,object? parameter=null)
        {
            if(command!=null&&!command.CanExecute(parameter))return;
            command?.Execute(parameter);completion.TrySetResult(result);
        }
        Button? primary=null,secondary=null,closeButton=null;
        Button Add(string label,Action run,bool accent=false)
        {
            var index=commands.ColumnDefinitions.Count;commands.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
            var button=playing?PlayerAction(label,run,accent):Action(label,run,color:accent?"#FFFFFF":Ink,background:accent?Orange:"#EEEEEF");
            button.MinHeight=48;button.HorizontalAlignment=HorizontalAlignment.Stretch;Grid.SetColumn(button,index);commands.Children.Add(button);return button;
        }
        if(!string.IsNullOrEmpty(dialog.CloseButtonText))closeButton=Add(dialog.CloseButtonText,()=>Finish(ContentDialogResult.None));
        if(!string.IsNullOrEmpty(dialog.SecondaryButtonText))
        {secondary=Add(dialog.SecondaryButtonText,()=>Finish(ContentDialogResult.Secondary,dialog.SecondaryButtonCommand,dialog.SecondaryButtonCommandParameter));secondary.SetBinding(Control.IsEnabledProperty,new Binding{Source=dialog,Path=new("IsSecondaryButtonEnabled")});}
        if(!string.IsNullOrEmpty(dialog.PrimaryButtonText))
        {primary=Add(dialog.PrimaryButtonText,()=>Finish(ContentDialogResult.Primary,dialog.PrimaryButtonCommand,dialog.PrimaryButtonCommandParameter),true);primary.SetBinding(Control.IsEnabledProperty,new Binding{Source=dialog,Path=new("IsPrimaryButtonEnabled")});}
        host.KeyDown+=(_,args)=>
        {
            if(args.Key==Windows.System.VirtualKey.Escape){Finish(ContentDialogResult.None);args.Handled=true;}
            else if(args.Key==Windows.System.VirtualKey.Enter&&FocusManager.GetFocusedElement(owner.XamlRoot) is not TextBox{AcceptsReturn:true})
            {
                if(dialog.DefaultButton==ContentDialogButton.Primary&&primary?.IsEnabled==true){Finish(ContentDialogResult.Primary,dialog.PrimaryButtonCommand,dialog.PrimaryButtonCommandParameter);args.Handled=true;}
                else if(dialog.DefaultButton==ContentDialogButton.Secondary&&secondary?.IsEnabled==true){Finish(ContentDialogResult.Secondary,dialog.SecondaryButtonCommand,dialog.SecondaryButtonCommandParameter);args.Handled=true;}
            }
        };
        AutomationProperties.SetName(surface,dialog.Title?.ToString()??"");host.Children.Add(surface);
        void SizeNative(object sender,SizeChangedEventArgs args){host.Width=owner.ActualWidth;host.Height=owner.ActualHeight;}
        if(nativeInput)
        {
            // Password and browser controls keep their native renderer, IME,
            // selection and accessibility. Windows composes this input island
            // above the FP16 scene using the display's SDR reference white.
            host.Width=owner.ActualWidth;host.Height=owner.ActualHeight;owner.SizeChanged+=SizeNative;
            nativePopup=new(){XamlRoot=owner.XamlRoot,Child=host,ShouldConstrainToRootBounds=false,IsLightDismissEnabled=false};shell.Children.Add(nativePopup);nativePopup.IsOpen=true;
        }
        else owner.Children.Add(host);
        if(hiddenChrome!=null)hiddenChrome.Visibility=Visibility.Collapsed;
        hdrDialogDismissals.Add(dialog,()=>Finish(ContentDialogResult.None));
        AnimatePlayerPopup(surface);FocusWhenLoaded((original as Control)??GlassDescendants(presenter).OfType<Control>().FirstOrDefault()??primary??secondary??closeButton!);
        using var canceled=lifetime.Token.Register(()=>DispatcherQueue.TryEnqueue(()=>Finish(ContentDialogResult.None)));
        try{return await completion.Task;}
        finally
        {
            hdrDialogDismissals.Remove(dialog);owner.SizeChanged-=SizeNative;
            if(nativePopup!=null){nativePopup.IsOpen=false;nativePopup.Child=null;shell.Children.Remove(nativePopup);}else owner.Children.Remove(host);
            presenter.Content=null;dialog.Content=original;activeGlassDialogHost=null;material.ReleaseVideo();
            if(hiddenChrome!=null&&ReferenceEquals(hiddenChrome,playerChrome)&&!closingPlayer&&!shutdownRunning)TouchPlayer();
            if(previous!=null&&UiTheme.IsGlassHostLoaded(previous))previous.Focus(FocusState.Programmatic);hdrSceneDirty=true;
        }
    }
}
