using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Luma.App;

public sealed partial class MainWindow
{
    private FrameworkElement? activeGlassDialogHost;
    private async Task<ContentDialogResult> ShowGlassDialogAsync(ContentDialog dialog)
    {
        if(HdrSceneRequested)return await ShowHdrDialogAsync(dialog);
        ControlFeedback.Install(dialog);
        var playing=playerOverlay!=null;
        var material=new PlayerGlassBrush(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Compositor,PlayerGlassStrength,panel:true);
        if(playing)dialog.RequestedTheme=shell.RequestedTheme;
        dialog.Background=UiTheme.Raw("#00000000");dialog.CornerRadius=new(28);dialog.BorderThickness=new(0);
        dialog.Resources["ContentDialogTopOverlay"]=UiTheme.Raw("#00000000");
        if(playing)dialog.Resources["ContentDialogSmokeFill"]=UiTheme.Raw("#00000000");
        var closed=false;Border? attached=null;Task? binding=null;
        bool Attach()
        {
            if(closed||attached!=null)return true;
            var dialogSpace=GlassDescendants(dialog).OfType<Grid>().FirstOrDefault(element=>element.Name=="DialogSpace");
            if(dialogSpace==null)return false;
            // CommandSpace normally repeats Background at a different origin.
            // Let the single full-panel lens show through the footer instead.
            var footer=GlassDescendants(dialog).OfType<Grid>().FirstOrDefault(element=>element.Name=="CommandSpace");
            if(footer!=null)footer.Background=UiTheme.Raw("#00000000");
            // Own the material element instead of modifying the lifetime of a
            // projected internal template element. The default focus, buttons,
            // scrolling and dialog dismissal keep their original template.
            var shellBorder=new Border{Name="WinfuseDialogGlass",Background=material,CornerRadius=new(28),IsHitTestVisible=false};
            Grid.SetRowSpan(shellBorder,Math.Max(1,dialogSpace.RowDefinitions.Count));
            activeGlassDialogHost=shellBorder;
            attached=shellBorder;
            if(playing)RegisterPlayerGlass(shellBorder,material,dialog);
            else UiTheme.TrackGlass(shellBorder,material,inputHost:dialog);
            dialogSpace.Children.Insert(0,shellBorder);
            RegisterLibraryGlass(shellBorder,material);UpdateGlassGeometry();
            StartupTrace.Mark("dialog-glass-tracked",new{shellBorder.IsLoaded,material.HasRefraction});
            return true;
        }
        async Task BindWhenReadyAsync()
        {
            // Opened can precede the template's first visual-tree commit on a
            // cold dialog. Retry on the UI dispatcher, never keep a projected
            // template object across awaits, and stop when dismissal begins.
            for(var attempt=0;attempt<30&&!closed;attempt++)
            {
                try{if(Attach())return;}
                catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or ObjectDisposedException)
                {if(closed)return;}
                await Task.Delay(16);
            }
            if(!closed)StartupTrace.Mark("dialog-glass-host-unavailable");
        }
        void Opened(ContentDialog sender,ContentDialogOpenedEventArgs args)=>binding=BindWhenReadyAsync();
        dialog.Opened+=Opened;
        var hiddenChrome=playing&&playerChrome?.Visibility==Visibility.Visible?playerChrome:null;
        if(hiddenChrome!=null)hiddenChrome.Visibility=Visibility.Collapsed;
        try{return await dialog.ShowAsync();}
        finally{closed=true;dialog.Opened-=Opened;if(binding!=null)await binding;activeGlassDialogHost=null;material.ReleaseVideo();
            if(hiddenChrome!=null&&ReferenceEquals(hiddenChrome,playerChrome)&&!closingPlayer&&!shutdownRunning)TouchPlayer();
        }
    }
    private static object[] GlassParentStates(DependencyObject host)
    {
        var parents=new List<object>();
        for(DependencyObject? parent=host;parent!=null;parent=VisualTreeHelper.GetParent(parent))
            if(parent is FrameworkElement element)parents.Add(new{type=element.GetType().Name,element.Name,element.IsLoaded,visibility=element.Visibility.ToString(),element.Opacity});
        return parents.ToArray();
    }
    private static IEnumerable<DependencyObject> GlassDescendants(DependencyObject root)
    {
        for(var index=0;index<VisualTreeHelper.GetChildrenCount(root);index++)
        {
            var child=VisualTreeHelper.GetChild(root,index);yield return child;
            foreach(var descendant in GlassDescendants(child))yield return descendant;
        }
    }
}
