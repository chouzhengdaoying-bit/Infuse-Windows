using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task CheckMetadataSettingsQaAsync(List<object> report)
    {
        var savedOrder=preferences.RatingSourceOrder.ToList();var savedTheme=preferences.Choices.GetValueOrDefault("外观");var savedLanguage=UiStrings.Language;
        async Task Click(Button button)
        {
            var peer=FrameworkElementAutomationPeer.CreatePeerForElement(button)??new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();await Task.Delay(150,lifetime.Token);shell.UpdateLayout();
        }
        ListView Enabled()=>GlassDescendants(overlay!).OfType<ListView>().Single(x=>x.Name=="EnabledRatingSources");
        string[] Order()=>Enabled().Items.Cast<ListViewItem>().Select(x=>(string)x.Tag).ToArray();
        Button Edit()=>GlassDescendants(overlay!).OfType<Button>().Single(x=>AutomationProperties.GetName(x)==UiStrings.Get("编辑评分源"));
        Button Done()=>GlassDescendants(overlay!).OfType<Button>().Single(x=>AutomationProperties.GetName(x)==UiStrings.Get("保存评分源"));
        try
        {
            foreach(var language in new[]{"en","zh-CN"})foreach(var theme in new[]{"浅色","深色"})
            {
                UiStrings.Use(language);preferences.Choices["外观"]=theme;ApplyTheme();InvalidateNavigationPages();settingsCategory="元数据和封面";Navigate("Settings",false);await Task.Delay(200,lifetime.Token);
                var toggles=GlassDescendants(settingsRows!).OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>().ToArray();
                if(!new[]{"自动下载元数据","内嵌海报优先","本地封面优先","本地元数据优先"}.All(label=>toggles.Any(x=>AutomationProperties.GetName(x)==UiStrings.Get(label))))throw new InvalidOperationException("Missing metadata controls");
                preferences.RatingSourceOrder=["imdb","metacritic"];ShowRatingSources();await Task.Delay(250,lifetime.Token);shell.UpdateLayout();
                var host=GlassDescendants(overlay!).OfType<Grid>().Single(x=>x.Name=="RatingSourcesPage");
                if(host.Background is not SolidColorBrush background||background.Color!=UiTheme.Page||host.ActualHeight>shell.ActualHeight-40||!Order().SequenceEqual(["imdb","metacritic"]))throw new InvalidOperationException("Rating editor geometry, readable page or initial order is incorrect");
                await Click(Edit());
                var all=GlassDescendants(overlay!).OfType<StackPanel>().Single(x=>x.Name=="AllRatingSources");
                if(all.Children.Count!=RatingSources.All.Count)throw new InvalidOperationException("Rating source list is incomplete");
                await Click(GlassDescendants(all).OfType<Button>().Single(x=>(string?)x.Tag=="add:letterboxd"));
                if(!Order().SequenceEqual(["imdb","metacritic","letterboxd"]))throw new InvalidOperationException("Adding a rating source failed");
                all=GlassDescendants(overlay!).OfType<StackPanel>().Single(x=>x.Name=="AllRatingSources");
                await Click(GlassDescendants(all).OfType<Button>().Single(x=>(string?)x.Tag=="remove:imdb"));
                if(!Order().SequenceEqual(["metacritic","letterboxd"])||!preferences.RatingSourceOrder.SequenceEqual(["imdb","metacritic"]))throw new InvalidOperationException("Draft edits changed saved preferences before completion");
                await Click(Done());
                if(!preferences.RatingSourceOrder.SequenceEqual(["metacritic","letterboxd"]))throw new InvalidOperationException("Rating source edits were not saved");
                await Click(Edit());all=GlassDescendants(overlay!).OfType<StackPanel>().Single(x=>x.Name=="AllRatingSources");
                await Click(GlassDescendants(all).OfType<Button>().Single(x=>(string?)x.Tag=="add:personal"));
                await Click(GlassDescendants(overlay!).OfType<Button>().Single(x=>AutomationProperties.GetName(x)==UiStrings.Get("关闭评分源")));await Task.Delay(220,lifetime.Token);
                if(overlay!=null||!preferences.RatingSourceOrder.SequenceEqual(["metacritic","letterboxd"]))throw new InvalidOperationException("Cancel should discard unsaved source changes");
                ShowRatingSources();await Task.Delay(250,lifetime.Token);var list=Enabled();var first=list.Items[0];list.Items.RemoveAt(0);list.Items.Add(first);
                await Click(GlassDescendants(overlay!).OfType<Button>().Single(x=>AutomationProperties.GetName(x)==UiStrings.Get("关闭评分源")));await Task.Delay(220,lifetime.Token);
                if(!preferences.RatingSourceOrder.SequenceEqual(["letterboxd","metacritic"]))throw new InvalidOperationException("Closing after reorder did not persist source order");
                var shown=(FlowPanel)RatingRow(new(){Id="source-order",Title="Source order",Path="fixture.mkv",Ratings=[new("Metacritic",70,100),new("IMDb",8,10),new("Letterboxd",4,5)]});
                if(shown.Children.Count!=2)throw new InvalidOperationException("Detail did not apply enabled sources");
                report.Add(new{scene="metadata-settings",language,theme,sources=RatingSources.All.Count,addRemove=true,saveCancel=true,reorder=true,detailSelection=true});
            }
        }
        finally
        {
            CloseOverlay();preferences.RatingSourceOrder=savedOrder;if(savedTheme==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=savedTheme;
            UiStrings.Use(savedLanguage);ApplyTheme();InvalidateNavigationPages();Navigate("Home",false);
        }
    }
}
