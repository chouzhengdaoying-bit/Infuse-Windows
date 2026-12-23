using System.Diagnostics;
using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Microsoft.UI.Input;

namespace Luma.App;

public sealed partial class MainWindow
{
    private readonly PlaybackSeekGesture seekGesture=new();
    private readonly Stopwatch inputClock=Stopwatch.StartNew();
    private DispatcherTimer? seekHoldTimer;

    private void BeginSeekKey(bool forward)
    {
        var speed=ReadPlayerNumber("speed");
        if(!seekGesture.Begin(forward,inputClock.Elapsed,speed>0?speed:player.Snapshot.Speed))return;
        seekHoldTimer??=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
        seekHoldTimer.Tick-=OnSeekHoldTick;seekHoldTimer.Tick+=OnSeekHoldTick;seekHoldTimer.Start();
    }

    private async void OnSeekHoldTick(object? sender,object e)
    {
        if(!seekGesture.TryHold(inputClock.Elapsed))return;
        seekHoldTimer?.Stop();
        if(playerOverlay==null||closingPlayer||playerDialog){await CancelSeekKeyAsync();return;}
        await ControlAsync(()=>player.SetSpeedAsync(2));TouchPlayer();
    }

    private async void OnPlayerKeyUp(object sender,KeyRoutedEventArgs e)
    {
        if(e.Key is not (VirtualKey.Left or VirtualKey.Right)||!seekGesture.Active||seekGesture.Forward!=(e.Key==VirtualKey.Right))return;
        e.Handled=true;seekHoldTimer?.Stop();var released=seekGesture.Release(inputClock.Elapsed);
        if(released.RestoreSpeed is {} speed)await ControlAsync(()=>player.SetSpeedAsync(speed));
        else if(released.Seek&&playerOverlay!=null&&!closingPlayer)await SeekTransportAsync(released.Forward);
        TouchPlayer();
    }

    private async Task CancelSeekKeyAsync()
    {
        seekHoldTimer?.Stop();
        if(seekGesture.Cancel() is {} speed&&playerOverlay!=null)await ControlAsync(()=>player.SetSpeedAsync(speed));
    }

    private async Task ChangeKeyboardVolumeAsync(bool increase)
    {
        if(playerVolume==null)return;
        playerVolume.Value=Math.Clamp(playerVolume.Value+(increase ? .05 : -.05),0,1);
        preferences.Choices["volume"]=Numeric(playerVolume.Value);
        await ControlAsync(()=>player.SetVolumeAsync(playerVolume.Value));
        SavePreferences();TouchPlayer();
    }

    private async void OnNavigationPointerPressed(object sender,PointerRoutedEventArgs e)
    {
        if(e.Handled)return;
        var kind=e.GetCurrentPoint(shell).Properties.PointerUpdateKind;
        if(kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed))return;
        e.Handled=true;
        if(playerOverlay!=null)
        {
            if(kind==PointerUpdateKind.XButton1Pressed)
            {
                if(playerMenu!=null)BackPlayerMenu();
                else if(playerAdvanced!=null){if(playerAdvancedBack is {} back)back();else ClosePlayerAdvanced();}
                else if(!playerDialog&&!openingPlayer)await ClosePlayerAsync();
            }
            return;
        }
        if(kind==PointerUpdateKind.XButton1Pressed)GoBack();else GoForward();
    }

    private static bool EditingPlayerValue(object? focused)=>focused is TextBox or PasswordBox or NumberBox or ComboBox or PlayerSeekBar or PlayerValueSlider;
    private static bool EditingTextValue(object? focused)=>focused is TextBox or PasswordBox or NumberBox or ComboBox;
}
