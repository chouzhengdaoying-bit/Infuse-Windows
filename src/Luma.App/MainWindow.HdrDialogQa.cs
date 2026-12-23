using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace Luma.App;

public sealed partial class MainWindow
{
    private async Task ShowManualHdrInputAsync()
    {
        var box=new TextBox{Header="Text",PlaceholderText="HDR input",MinWidth=320};
        var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,Title="HDR Input Test",Content=box,PrimaryButtonText="Apply",CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Primary};
        await ShowGlassDialogAsync(dialog);
    }
    private async Task RunHdrDialogQaAsync()
    {
        var results=new List<object>();var output=Path.Combine(AppContext.BaseDirectory,"hdr-dialog-qa.json");var appearance=preferences.Choices.GetValueOrDefault("外观");
        try
        {
            if(!HdrSceneRequested)throw new InvalidOperationException("HDR scene is required");await SelectQaDisplayAsync();
            foreach(var playing in new[]{false,true})
            {
                if(playing)await OpenLocalFileAsync(Environment.GetCommandLineArgs().Skip(1).First(File.Exists));
                foreach(var theme in new[]{"浅色","深色"})
                {
                    preferences.Choices["外观"]=theme;ApplyTheme();if(!playing){InvalidateNavigationPages();Navigate("Home",false);}await Task.Delay(200,lifetime.Token);
                    var text=new TextBox{Text="HDR input",MinWidth=240};var dialog=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,Title="HDR Input",Content=text,PrimaryButtonText="Apply",CloseButtonText="Cancel",IsPrimaryButtonEnabled=false};
                    var shown=ShowGlassDialogAsync(dialog);await Task.Delay(300,lifetime.Token);
                    if(activeGlassDialogHost==null||hdrDialogDismissals.Count!=1)throw new InvalidOperationException("HDR dialog was not attached");
                    var host=hdrDialogDismissals.Keys.Single();var buttons=GlassDescendants(playerOverlay??shell).OfType<Button>().Where(x=>AutomationProperties.GetName(x)=="Apply").ToArray();
                    if(buttons.Length!=1||buttons[0].IsEnabled)throw new InvalidOperationException("HDR dialog lost its disabled primary state");
                    text.Text="Updated 中文 HDR";dialog.IsPrimaryButtonEnabled=true;await Task.Delay(150,lifetime.Token);
                    hdrSceneDirty=true;PaintHdrScene();
                    if(hdrScene==null||hdrSceneRenderer?.InputPaints is not >0||!buttons[0].IsEnabled)throw new InvalidOperationException("HDR dialog input or bound primary state was not rendered");
                    var peer=FrameworkElementAutomationPeer.CreatePeerForElement(buttons[0])??new ButtonAutomationPeer(buttons[0]);((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                    if(await shown!=ContentDialogResult.Primary||text.Text!="Updated 中文 HDR"||activeGlassDialogHost!=null||hdrDialogDismissals.Count!=0)throw new InvalidOperationException("HDR dialog did not return its edited value and release its host");
                    var canceled=new ContentDialog{XamlRoot=shell.XamlRoot,RequestedTheme=shell.RequestedTheme,Title="HDR cancel",Content="Cancel and reopen",CloseButtonText="Cancel"};var pending=ShowGlassDialogAsync(canceled);await Task.Delay(180,lifetime.Token);HideGlassDialog(canceled);
                    if(await pending!=ContentDialogResult.None||hdrDialogDismissals.Count!=0)throw new InvalidOperationException("Programmatic HDR dialog dismissal failed");
                    results.Add(new{playing,theme,input=true,binding=true,primary=true,cancel=true,frames=hdrSceneFrames,unsupported=hdrSceneRenderer?.Unsupported.ToArray()??[]});
                }
            }
            await ClosePlayerAsync();await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=true,results},new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex){await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{passed=false,results,error=ex.ToString()},new JsonSerializerOptions{WriteIndented=true}));}
        finally{foreach(var close in hdrDialogDismissals.Values.ToArray())close();if(appearance==null)preferences.Choices.Remove("外观");else preferences.Choices["外观"]=appearance;ApplyTheme();}
    }
}
