using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using Luma.Core;

namespace Luma.App;

public sealed partial class MainWindow
{
    private Action? finishPlayerPageTransition,playerAdvancedBack;
    private Grid? playerSettingsHost;
    private Border? playerSettingsTabs;

    private Action StartPlayerMotion(FrameworkElement element,Vector3 from,Vector3 to,int duration,bool fade=false)
    {
        var stopHdrMotion=HdrCompositionState.Dynamic(element);var hdrClock=System.Diagnostics.Stopwatch.StartNew();
        var visual=ElementCompositionPreview.GetElementVisual(element);var compositor=visual.Compositor;
        var easing=AnimationCadence.Easing(compositor);
        var animation=compositor.CreateVector3KeyFrameAnimation();animation.Target="Translation";
        animation.Duration=TimeSpan.FromMilliseconds(duration);
        animation.InsertKeyFrame(0,from);
        foreach(var time in AnimationCadence.Samples(duration,24))
        {
            var t=(float)(time/duration);var p=(float)AnimationPerformancePolicy.SceneProgress(t);
            animation.InsertKeyFrame(t,Vector3.Lerp(from,to,p),easing);
        }
        animation.InsertKeyFrame(1,to,easing);element.Translation=from;element.StartAnimation(animation);
        ScalarKeyFrameAnimation? opacity=null;
        if(fade)
        {
            HdrCompositionState.Register(element,()=>new(Opacity:AnimationPerformancePolicy.SceneProgress((float)Math.Clamp((AnimationCadence.Balanced?AnimationPerformancePolicy.QuantizeTime(hdrClock.Elapsed.TotalMilliseconds):hdrClock.Elapsed.TotalMilliseconds)/duration,0,1))));
            opacity=compositor.CreateScalarKeyFrameAnimation();opacity.Duration=animation.Duration;
            opacity.InsertKeyFrame(0,0);
            foreach(var time in AnimationCadence.Samples(duration,24))
            {var t=(float)(time/duration);opacity.InsertKeyFrame(t,(float)AnimationPerformancePolicy.SceneProgress(t),easing);}
            opacity.InsertKeyFrame(1,1,easing);visual.StartAnimation("Opacity",opacity);
        }
        var finished=false;
        return ()=>
        {
            if(finished)return;finished=true;
            element.StopAnimation(animation);element.Translation=to;
            stopHdrMotion();if(fade)HdrCompositionState.Remove(element);
            if(opacity!=null){visual.StopAnimation("Opacity");visual.Opacity=1;opacity.Dispose();}
            animation.Dispose();easing.Dispose();
        };
    }

    private void AnimatePlayerPopup(FrameworkElement surface,bool fromOrigin=true)
    {
        if(!preferences.GetToggle("页面切换动画",true))return;
        if(fromOrigin)RememberPopupOrigin(surface);
        surface.Opacity=0;
        void Start(object sender,RoutedEventArgs args)
        {
            surface.Loaded-=Start;surface.Opacity=1;
            var finish=(fromOrigin?StartOriginMotion(surface,false):null)??StartPlayerMotion(surface,Vector3.Zero,Vector3.Zero,180,true);
            _=Complete();
            async Task Complete(){try{await Task.Delay(212,lifetime.Token);}catch(OperationCanceledException){}finally{finish();}}
        }
        if(surface.IsLoaded)Start(surface,new RoutedEventArgs());else surface.Loaded+=Start;
    }

    private void PresentPlayerPage(Grid page,Grid? outgoing,bool forward,bool animate=true)
    {
        var overlayStage=playerOverlay;if(overlayStage==null)return;
        if(playerSettingsHost==null)
        {
            playerSettingsHost=new Grid{CornerRadius=new(28),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            SizePlayerSettingsPage(playerSettingsHost);
            playerSettingsHost.Children.Add(PlayerGlass(new Grid(),28,prominent:true,readable:true));
            overlayStage.Children.Add(playerSettingsHost);AnimatePlayerPopup(playerSettingsHost);
        }
        var stage=playerSettingsHost;SizePlayerSettingsPage(stage);
        var dock=page.Children.OfType<Border>().FirstOrDefault(x=>x.Name=="PlayerSettingsTabs");
        if(dock!=null)
        {
            page.Children.Remove(dock);
            if(playerSettingsTabs!=null)stage.Children.Remove(playerSettingsTabs);
            playerSettingsTabs=dock;stage.Children.Add(dock);
        }
        var animated=animate&&outgoing!=null&&preferences.GetToggle("页面切换动画",true);
        if(animated&&forward)RememberPageOrigin(page,outgoing!);
        if(animated&&forward)page.Opacity=0;
        if(!forward&&outgoing!=null&&stage.Children.Contains(outgoing))stage.Children.Insert(stage.Children.IndexOf(outgoing),page);
        else stage.Children.Insert(playerSettingsTabs!=null?stage.Children.IndexOf(playerSettingsTabs):stage.Children.Count,page);
        if(!animated)
        {if(outgoing!=null)stage.Children.Remove(outgoing);return;}
        if(outgoing!=null)outgoing.IsHitTestVisible=false;
        Action? finishIn=null,finishOut=null,completion=null;
        var done=false;
        void Finish()
        {
            if(done)return;done=true;page.Loaded-=Start;finishIn?.Invoke();finishOut?.Invoke();page.Translation=Vector3.Zero;page.Opacity=1;
            if(outgoing!=null)stage.Children.Remove(outgoing);
            if(ReferenceEquals(finishPlayerPageTransition,completion))finishPlayerPageTransition=null;
        }
        completion=Finish;finishPlayerPageTransition=completion;
        void Start(object sender,RoutedEventArgs args)
        {
            page.Loaded-=Start;if(done)return;
            if(!ReferenceEquals(stage,playerSettingsHost)||!ReferenceEquals(page,playerAdvanced)){Finish();return;}
            page.Opacity=1;
            if(forward)
            {
                if(outgoing!=null)outgoing.Opacity=0;
                finishIn=StartOriginMotion(page,false)??StartPlayerMotion(page,Vector3.Zero,Vector3.Zero,180,true);
            }
            else if(outgoing!=null)
            {
                RestorePageOrigin(outgoing,page);
                finishOut=StartOriginMotion(outgoing,true);
            }
            _=Complete();
        }
        if(page.IsLoaded)Start(page,new RoutedEventArgs());else page.Loaded+=Start;
        async Task Complete(){try{await Task.Delay(252,lifetime.Token);}catch(OperationCanceledException){}finally{Finish();}}
    }

    private void ShowPlayerSelectionPage(string title,IEnumerable<(string Label,string Icon,Action Action)> entries)
    {
        finishPlayerPageTransition?.Invoke();var previous=playerAdvanced;if(previous==null)return;
        var parent=advancedTab;var page=new Grid{Name="PlayerSelectionPage",Background=UiTheme.Raw("#000000"),RequestedTheme=ElementTheme.Dark};
        page.RowDefinitions.Add(new(){Height=new(86)});page.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        playerAdvanced=page;playerAdvancedBack=()=>ShowPlayerAdvanced(parent,true);
        var underlay=AdvancedUnderlay(page);
        var header=new Grid();var caption=PlayerText(title,24);
        caption.HorizontalAlignment=HorizontalAlignment.Center;caption.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(caption);underlay.Children.Add(header);
        var back=PlayerGlass(PlayerIcon("back",()=>playerAdvancedBack?.Invoke(),"返回",54,29));
        back.HorizontalAlignment=HorizontalAlignment.Left;back.VerticalAlignment=VerticalAlignment.Center;back.Margin=new(30,0,0,0);page.Children.Add(back);
        var rows=new StackPanel{Margin=new(36,0,36,115)};
        foreach(var entry in entries)
        {
            var content=new Grid{MinHeight=76,ColumnSpacing=20,Padding=new(0,16,0,16)};
            content.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});content.ColumnDefinitions.Add(new(){Width=new(30)});
            var text=PlayerText(entry.Label,22);text.VerticalAlignment=VerticalAlignment.Center;content.Children.Add(text);
            if(entry.Icon=="check"){var check=UiIcons.DrawPlayback("check",24,"#FF9500");check.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(check,1);content.Children.Add(check);}
            var button=Button(content,entry.Action,entry.Label,"#00000000",0);button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.BorderBrush=UiTheme.Raw("#353539");button.BorderThickness=new(0,0,0,1);rows.Children.Add(button);
        }
        var scroll=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetRow(scroll,1);underlay.Children.Add(scroll);
        PresentPlayerPage(page,previous,true);
    }
}
