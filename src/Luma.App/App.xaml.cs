using Microsoft.UI.Xaml;
namespace Luma.App;
public partial class App : Application
{
    private Window? window;
    public App() { StartupTrace.Mark("app-start");InitializeComponent(); UnhandledException += (_, e) => { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), e.Exception + Environment.NewLine); }; }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try{window=new MainWindow();window.Activate();}
        catch(Exception ex){File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"crash.log"),ex+Environment.NewLine);throw;}
    }
}
