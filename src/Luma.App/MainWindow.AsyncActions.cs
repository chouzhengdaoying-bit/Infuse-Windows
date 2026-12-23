using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Luma.App;

public sealed partial class MainWindow
{
    private static void FocusWhenLoaded(Control control)
    {
        if(control.IsLoaded){control.Focus(FocusState.Programmatic);return;}
        void Ready(object sender,RoutedEventArgs args){control.Loaded-=Ready;control.Focus(FocusState.Programmatic);}
        control.Loaded+=Ready;
    }
    // Action-based button/menu factories cannot catch an async void lambda
    // after its first await. Keep the whole operation inside this boundary.
    private Action AwaitUiAction(Func<Task> action)
    {
        var running=false;
        return async () =>
        {
            if(running||shutdownRunning)return;
            running=true;
            try{await action();}
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            catch(Exception ex){if(!shutdownRunning)ShowError(ex);}
            finally{running=false;}
        };
    }
}
