using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Luma.App;

public sealed partial class MainWindow
{
    private sealed record QuickMenuFrame(Grid Layer,Border Surface,Button[] Choices,FrameworkElement? ReturnFocus,string Title)
    {public Button? LastFocus{get;set;}}
    private QuickMenuFrame? currentQuickMenu;
    private readonly Stack<QuickMenuFrame> quickMenuParents=[];

    private void RetireQuickMenu(QuickMenuFrame frame)
    {
        if(originRuns.TryGetValue(frame.Surface,out var run))run.Finish();
        if(frame.Layer.Parent is Panel stage)stage.Children.Remove(frame.Layer);
    }
    private void ForgetPlayerMenuParents()
    {
        // Dismissing the whole hierarchy returns to its toolbar control. The
        // child must never shrink towards a now invisible parent row.
        if(currentQuickMenu is {} current&&quickMenuParents.Count>0)
        {
            var root=quickMenuParents.Last();
            if(popupMotionOrigins.TryGetValue(root.Surface,out var origin))
            {popupMotionOrigins.Remove(current.Surface);popupMotionOrigins.Add(current.Surface,origin);}
        }
        foreach(var parent in quickMenuParents)RetireQuickMenu(parent);
        quickMenuParents.Clear();currentQuickMenu=null;
    }
    private void BackPlayerMenu()
    {
        if(currentQuickMenu is not {} child||!quickMenuParents.TryPop(out var parent)){ClosePlayerMenu();return;}
        if(originRuns.TryGetValue(child.Surface,out var run))run.Finish();
        child.Layer.IsHitTestVisible=false;
        parent.Layer.Visibility=Visibility.Visible;parent.Layer.IsHitTestVisible=true;parent.Layer.UpdateLayout();
        playerMenu=parent.Layer;currentQuickMenu=parent;TouchPlayer();
        void Remove()=>RetireQuickMenu(child);
        if(!ClosePopupToOrigin(child.Surface,Remove))Remove();
        var target=child.ReturnFocus as Control??parent.Choices.FirstOrDefault();
        target?.Focus(FocusState.Programmatic);
    }
    private bool QuickMenuOwnsKeyboard(KeyRoutedEventArgs args)
    {
        if(currentQuickMenu is not {} frame||!ReferenceEquals(playerMenu,frame.Layer))return false;
        if(args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)
        {
            var focused=FocusManager.GetFocusedElement(frame.Layer.XamlRoot);
            var index=Array.FindIndex(frame.Choices,x=>ReferenceEquals(x,focused));
            var next=args.Key switch
            {
                VirtualKey.Home=>0,VirtualKey.End=>frame.Choices.Length-1,
                VirtualKey.Up=>index<=0?frame.Choices.Length-1:index-1,
                _=>index<0||index==frame.Choices.Length-1?0:index+1
            };
            if(next>=0&&next<frame.Choices.Length)frame.Choices[next].Focus(FocusState.Keyboard);
            args.Handled=true;
        }
        else if(args.Key==VirtualKey.Left&&quickMenuParents.Count>0){BackPlayerMenu();args.Handled=true;}
        // Let Tab and activation keys reach the focused menu control.
        return true;
    }
    private void PresentQuickPlayerMenu(string title,IEnumerable<(string Label,string Icon,Action Action)> entries,int branchCount,bool sibling)
    {
        if(playerAdvanced!=null&&title.Length>0){ClosePlayerMenu();ShowPlayerSelectionPage(title,entries);return;}
        if(playerOverlay is not {} stage)return;
        var anchor=invokedMotionOrigin?.Anchor.TryGetTarget(out var source)==true?source:null;
        var nested=title.Length>0&&currentQuickMenu is {} existing&&anchor!=null&&
            GlassDescendants(existing.Layer).Any(element=>ReferenceEquals(element,anchor));
        var replacing=sibling&&nested;MotionOrigin? replacementOrigin=null;
        if(replacing&&currentQuickMenu is {} old)
        {
            popupMotionOrigins.TryGetValue(old.Surface,out replacementOrigin);
            anchor=old.ReturnFocus;nested=false;ClosePlayerMenu(animate:false);
        }
        if(nested&&currentQuickMenu is {} previous)
        {
            if(originRuns.TryGetValue(previous.Surface,out var running))running.Finish();
            previous.Layer.Visibility=Visibility.Collapsed;previous.Layer.IsHitTestVisible=false;quickMenuParents.Push(previous);
        }
        else ClosePlayerMenu();
        var layer=new Grid{Name="PlayerQuickMenu",TabFocusNavigation=KeyboardNavigationMode.Cycle};playerMenu=layer;
        var outside=DismissTarget(ClosePlayerMenu,"关闭菜单");
        outside.IsTabStop=false;outside.HorizontalAlignment=HorizontalAlignment.Stretch;outside.VerticalAlignment=VerticalAlignment.Stretch;layer.Children.Add(outside);
        var body=new Grid{Padding=new(16)};body.RowDefinitions.Add(new(){Height=GridLength.Auto});body.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        if(title.Length>0)
        {
            var heading=new Grid{ColumnSpacing=12,MinHeight=48,Padding=new(12,4,12,8)};
            heading.ColumnDefinitions.Add(new(){Width=new(24)});heading.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
            var back=UiIcons.DrawPlayback(nested?"back":"close",21,PlayerPalette.Symbol);back.VerticalAlignment=VerticalAlignment.Center;heading.Children.Add(back);
            var caption=PlayerGlyphContrast(PlayerText(title,18));caption.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(caption,1);heading.Children.Add(caption);
            var header=Button(heading,BackPlayerMenu,nested?"返回播放选项":"关闭菜单","#00000000",14,focusRim:false);
            header.Style=(Style)Application.Current.Resources["PlayerMenuButton"];
            header.HorizontalAlignment=HorizontalAlignment.Stretch;header.HorizontalContentAlignment=HorizontalAlignment.Stretch;body.Children.Add(header);
        }
        var rows=new StackPanel{Spacing=3};var choices=new List<Button>();Button? selectedChoice=null;var index=0;
        foreach(var entry in entries)
        {
            var branch=index++<branchCount;
            var row=new Grid{ColumnSpacing=14,MinHeight=56};row.ColumnDefinitions.Add(new(){Width=new(28)});row.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});
            if(branch)row.ColumnDefinitions.Add(new(){Width=new(16)});
            FrameworkElement icon=entry.Icon.Length==0?new Border{Width=23,Height=23}:UiIcons.DrawPlayback(entry.Icon,26,entry.Icon=="check"?PlayerPalette.Accent:PlayerPalette.Symbol);
            icon.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(icon);
            var text=PlayerText(entry.Label,22);text.Name="QuickMenuLabel";text.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;text.TextWrapping=TextWrapping.Wrap;text.MaxLines=0;text.TextTrimming=TextTrimming.None;
            // Use the HDR line breaks for both layout and drawing. XAML can
            // otherwise reserve fewer lines for mixed-language track names.
            var labelSource=text.Text;double measuredWidth=-1;
            row.SizeChanged+=(_,_)=>
            {
                var width=row.ActualWidth-28-14-(branch?30:0)-text.Padding.Left-text.Padding.Right;
                if(width<=0||Math.Abs(width-measuredWidth)<.25)return;
                measuredWidth=width;
                var wrapped=HdrUiTreeRenderer.WrapText(text,labelSource,(float)width);
                if(text.Text!=wrapped)text.Text=wrapped;
            };
            var readable=PlayerGlyphContrast(text);readable.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(readable,1);row.Children.Add(readable);
            if(branch){var arrow=UiIcons.DrawPlayback("chevron",17,PlayerPalette.Symbol);arrow.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(arrow,2);row.Children.Add(arrow);}
            var button=Button(row,entry.Action,entry.Label,"#00000000",14,focusRim:false);button.Name=branch?"QuickMenuBranch":"QuickMenuChoice";
            button.Style=(Style)Application.Current.Resources["PlayerMenuButton"];
            button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.Padding=new(12,6,12,6);
            var focusMark=new Border{Name="QuickMenuFocusMark",Width=2,Height=20,CornerRadius=new(1),Background=PlayerPalette.Accent,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Margin=new(-8,0,0,0),Visibility=Visibility.Collapsed,IsHitTestVisible=false};row.Children.Add(focusMark);
            button.GotFocus+=(_,_)=>focusMark.Visibility=button.FocusState==FocusState.Keyboard?Visibility.Visible:Visibility.Collapsed;
            button.LostFocus+=(_,_)=>focusMark.Visibility=Visibility.Collapsed;
            if(entry.Label.Length>40)ToolTipService.SetToolTip(button,UiStrings.Get(entry.Label));rows.Children.Add(button);choices.Add(button);if(entry.Icon=="check")selectedChoice=button;
        }
        var scroller=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollMode=ScrollMode.Disabled};Grid.SetRow(scroller,1);body.Children.Add(scroller);
        var surface=PlayerGlass(body,30,panel:true);surface.Name="ReadablePlayerMenu";surface.HorizontalAlignment=HorizontalAlignment.Right;surface.VerticalAlignment=VerticalAlignment.Bottom;
        currentQuickMenu=new(layer,surface,choices.ToArray(),anchor,title);
        var focusFrame=currentQuickMenu;foreach(var choice in choices)choice.GotFocus+=(_,_)=>focusFrame.LastFocus=choice;
        void Position()
        {
            var bottom=playerBottom?.Visibility==Visibility.Visible?128d:20d;
            if(playerActionsGlass!=null&&PlayerGlassHostVisible(playerActionsGlass)&&playerChrome!=null)
            {
                var top=playerActionsGlass.TransformToVisual(playerChrome).TransformPoint(new Windows.Foundation.Point(0,0)).Y;
                bottom=Math.Max(bottom,stage.ActualHeight-top+12);
            }
            var right=Math.Clamp(stage.ActualWidth*.085,22,110);
            surface.Width=Math.Max(1,Math.Min(Math.Min(360,Math.Max(300,stage.ActualWidth*.28)),stage.ActualWidth-right-20));
            surface.Margin=new(20,20,right,bottom);surface.MaxHeight=Math.Max(1,stage.ActualHeight-bottom-20);
        }
        void Resize(object sender,SizeChangedEventArgs args)=>Position();
        void Loaded(object sender,RoutedEventArgs args){surface.Loaded-=Loaded;Position();stage.SizeChanged+=Resize;}
        surface.Loaded+=Loaded;surface.Unloaded+=(_,_)=>{surface.Loaded-=Loaded;stage.SizeChanged-=Resize;};
        if(!replacing)AnimatePlayerPopup(surface);
        else if(replacementOrigin!=null)popupMotionOrigins.Add(surface,replacementOrigin);
        layer.Children.Add(surface);stage.Children.Add(layer);TouchPlayer();stage.UpdateLayout();Position();
        var first=selectedChoice??choices.FirstOrDefault();if(first!=null)FocusWhenLoaded(first);
    }
}
