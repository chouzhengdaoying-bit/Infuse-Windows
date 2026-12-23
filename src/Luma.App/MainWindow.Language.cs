using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Luma.App;

public sealed partial class MainWindow
{
    private void ApplyInterfaceLanguage()
    {
        preferences.InterfaceLanguage=UiStrings.Normalize(preferences.InterfaceLanguage);
        UiStrings.Use(preferences.InterfaceLanguage);
        shell.Language=UiStrings.English?"en-US":"zh-CN";
        // The portable app has no package identity; ApplicationLanguages'
        // global override requires one. Use our resources and the XAML root.
        glassNavigation?.RefreshLanguage();playbackInfoDetails=null;
    }
    private async Task ChooseInterfaceLanguageAsync()
    {
        var languages=new[]{"en","zh-CN"};
        // Keep both language names in their own language so either is findable.
        var list=new ListView{ItemsSource=new[]{"English","简体中文"},SelectionMode=ListViewSelectionMode.Single,SelectedIndex=Array.IndexOf(languages,preferences.InterfaceLanguage)};
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,FontFamily=UiTheme.TextFont,Title=UiStrings.Get("界面语言"),Content=list,PrimaryButtonText=UiStrings.Get("完成"),CloseButtonText=UiStrings.Get("取消"),DefaultButton=ContentDialogButton.Primary};
        if(await ShowGlassDialogAsync(dialog)!=ContentDialogResult.Primary||list.SelectedIndex<0)return;
        preferences.InterfaceLanguage=languages[list.SelectedIndex];ApplyInterfaceLanguage();SavePreferences();CloseOverlay();DrawPage();
    }
}
