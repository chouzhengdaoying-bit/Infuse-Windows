using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Luma.App;

public sealed partial class MainWindow
{
    private void CacheStorageSetting()
    {
        var value=TextRaw("—",16,color:Orange);var row=Row(8);row.Children.Add(value);row.Children.Add(UiIcons.Draw("trash",21,Orange));
        var clear=Button(row,AwaitUiAction(ClearMetadataCacheAsync),"清除元数据缓存","#FAFAFA");clear.Padding=new(12,6,0,6);SettingRow("缓存大小",clear);
        _=UpdateSize();
        async Task UpdateSize()
        {
            try
            {
                var size=await MetadataDiskCache.Shared.MeasureAsync(lifetime.Token);
                value.Text=size.Bytes>=1024*1024?$"{size.Bytes/(1024d*1024):0.0} MB":$"{size.Bytes/1024d:0.#} KB";
                AutomationProperties.SetName(clear,UiStrings.Get("清除元数据缓存")+" · "+value.Text);
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){value.Text=UiStrings.Get("暂不可用");}
        }
    }

    private void ShowRatingSources()
    {
        CloseOverlay();
        var draft=RatingSources.Normalize(preferences.RatingSourceOrder);var editing=false;
        var returnFocus=invokedMotionOrigin?.Anchor.TryGetTarget(out var origin)==true?origin as Control:null;
        var host=new Grid{Background=Brush("#FAFAFA"),TabFocusNavigation=Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle};overlay=host;
        var surface=new Grid{Name="RatingSourcesPage",Width=Math.Min(660,Math.Max(300,PageWidth-48)),Height=Math.Max(240,shell.ActualHeight-48),Padding=new(24),Background=Brush("#FAFAFA"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        surface.RowDefinitions.Add(new(){Height=GridLength.Auto});surface.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        void Save()
        {
            var order=RatingSources.Normalize(draft);
            if(order.SequenceEqual(preferences.RatingSourceOrder))return;
            var added=order.Except(preferences.RatingSourceOrder).Any();
            preferences.RatingSourceOrder=order;
            SavePreferences();
            // Reordering or closing an unchanged list needs no provider I/O.
            // UI tests exercise draft/save/cancel without touching the real library.
            if(added&&!StartupTrace.LocalQa)_=RefreshMissingRatingsAsync();
        }
        void Close()
        {
            if(ReferenceEquals(overlay,host))overlayCloseAction=null;
            if(!editing)
            {
                var current=GlassDescendants(host).OfType<ListView>().FirstOrDefault(x=>x.Name=="EnabledRatingSources");
                if(current!=null)draft=current.Items.Cast<ListViewItem>().Select(x=>(string)x.Tag).ToList();Save();
            }
            void Remove(){shell.Children.Remove(host);if(ReferenceEquals(overlay,host))overlay=null;returnFocus?.Focus(FocusState.Programmatic);}
            if(!ClosePopupToOrigin(surface,Remove))Remove();
        }
        var header=new Grid{Height=52};var title=Text("评分源",23,true);title.HorizontalAlignment=HorizontalAlignment.Center;title.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(title);
        var close=IconButton("close",Close,"关闭评分源",40);close.HorizontalAlignment=HorizontalAlignment.Left;header.Children.Add(close);
        close.Background=UiTheme.Glass();UiTheme.TrackGlass(close,uniform:UiTheme.Page);
        var edit=Action("编辑",()=>{},"编辑评分源");edit.HorizontalAlignment=HorizontalAlignment.Right;header.Children.Add(edit);surface.Children.Add(header);
        var content=new StackPanel{Spacing=12,Margin=new(0,24,0,0)};
        var enabled=new ListView{Name="EnabledRatingSources",SelectionMode=ListViewSelectionMode.None,CanDragItems=true,CanReorderItems=true,AllowDrop=true,Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        AutomationProperties.SetName(enabled,UiStrings.Get("已启用评分"));
        void Capture()=>draft=enabled.Items.Cast<ListViewItem>().Select(x=>(string)x.Tag).ToList();
        enabled.DragItemsCompleted+=(_,_)=>Capture();
        var available=new StackPanel{Name="AllRatingSources"};var allLabel=Text("所有评分",16,true,Gray);allLabel.Margin=new(0,24,0,0);
        Grid SourceRow(RatingSource source,bool active,bool all)
        {
            var row=new Grid{MinHeight=62,Padding=new(0,10,0,10),ColumnSpacing=16,BorderBrush=Brush("#DEDEE1"),BorderThickness=new(0,0,0,1)};
            row.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var label=Text(source.Label,17);label.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(label);
            if(editing||all)
            {
                var button=IconButton(active?"minus":"plus",()=>{Capture();if(draft.Contains(source.Id))draft.Remove(source.Id);else draft.Add(source.Id);Render();},UiStrings.Get(active?"移除评分源":"添加评分源")+" · "+UiStrings.Get(source.Label),28,"#FFFFFF",active?"#FF453A":"#30D158");
                button.Tag=(active?"remove:":"add:")+source.Id;
                Grid.SetColumn(button,1);row.Children.Add(button);
            }
            else{var handle=UiIcons.Draw("reorder",22,Gray);handle.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(handle,1);row.Children.Add(handle);}
            return row;
        }
        void Render()
        {
            edit.Content=editing?UiIcons.Draw("check",24,"#FFFFFF"):Text("编辑",16,true);edit.Background=editing?UiTheme.Raw(Orange):UiTheme.Glass();if(!editing)UiTheme.TrackGlass(edit,uniform:UiTheme.Page);
            AutomationProperties.SetName(edit,UiStrings.Get(editing?"保存评分源":"编辑评分源"));
            enabled.Items.Clear();available.Children.Clear();
            foreach(var id in draft)
            {
                var source=RatingSources.All.First(x=>x.Id==id);
                var item=new ListViewItem{Tag=id,Content=SourceRow(source,true,false),HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new(0)};
                // Alt + Up/Down provides the same ordering operation without dragging.
                item.KeyDown+=(_,args)=>
                {
                    if(args.Key is not (Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)||!Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))return;
                    Capture();var at=draft.IndexOf(id);var next=at+(args.Key==Windows.System.VirtualKey.Up?-1:1);
                    if(next>=0&&next<draft.Count){draft.RemoveAt(at);draft.Insert(next,id);Render();((ListViewItem)enabled.Items[next]).Focus(FocusState.Keyboard);}args.Handled=true;
                };
                enabled.Items.Add(item);
            }
            foreach(var source in RatingSources.All)available.Children.Add(SourceRow(source,draft.Contains(source.Id),true));
            available.Visibility=editing?Visibility.Visible:Visibility.Collapsed;allLabel.Visibility=available.Visibility;
        }
        content.Children.Add(Text("已启用评分",16,true,Gray));content.Children.Add(enabled);
        content.Children.Add(allLabel);content.Children.Add(available);
        edit.Click+=(_,_)=>{Capture();if(editing)Save();editing=!editing;Render();};
        var scroll=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetRow(scroll,1);surface.Children.Add(scroll);
        surface.KeyDown+=(_,args)=>{if(args.Key==Windows.System.VirtualKey.Escape){Close();args.Handled=true;}};
        Render();host.Children.Add(surface);shell.Children.Add(host);overlayCloseAction=Close;AnimatePlayerPopup(surface);FocusWhenLoaded(edit);
    }
}
