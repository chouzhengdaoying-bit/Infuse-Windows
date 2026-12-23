using Luma.Core;
using Luma.Infrastructure;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace Luma.App;

public sealed partial class MainWindow
{
    private string? rememberedSubtitle;
    private static bool ModifierDown(VirtualKey key)=>(InputKeyboardSource.GetKeyStateForCurrentThread(key)&CoreVirtualKeyStates.Down)!=0;
    private void RegisterShortcuts()
    {
        shell.KeyboardAcceleratorPlacementMode=KeyboardAcceleratorPlacementMode.Hidden;
        RegisterFileDrop(shell);
        void Bind(VirtualKey key,VirtualKeyModifiers modifiers,Func<Task> action)
        {
            var accelerator=new KeyboardAccelerator{Key=key,Modifiers=modifiers};
            accelerator.Invoked+=async (_,args)=>{args.Handled=true;if(playerDialog||openingPlayer||shutdownRunning)return;try{await action();}catch(Exception ex){ShowError(ex);}};
            shell.KeyboardAccelerators.Add(accelerator);
        }
        Bind(VirtualKey.O,VirtualKeyModifiers.Control,()=>PickLocalFileAsync(false));
        Bind(VirtualKey.O,VirtualKeyModifiers.Control|VirtualKeyModifiers.Shift,()=>PickLocalFileAsync(true));
        Bind(VirtualKey.I,VirtualKeyModifiers.Control,()=>playerOverlay!=null?ShowPlaybackInfoAsync():Task.CompletedTask);
        Bind(VirtualKey.P,VirtualKeyModifiers.Control,()=>{if(playerOverlay!=null)ToggleCompactPlayer();return Task.CompletedTask;});
        Bind(VirtualKey.F1,VirtualKeyModifiers.None,ShowShortcutsAsync);
        Bind(VirtualKey.Left,VirtualKeyModifiers.Menu,async()=>{if(playerOverlay!=null)await ClosePlayerAsync();else GoBack();});
        Bind(VirtualKey.Right,VirtualKeyModifiers.Menu,()=>{if(playerOverlay==null)GoForward();return Task.CompletedTask;});
    }
    private void RegisterFileDrop(UIElement target)
    {
        target.AllowDrop=true;
        target.DragOver+=(_,args)=>args.AcceptedOperation=!playerDialog&&!openingPlayer&&args.DataView.Contains(StandardDataFormats.StorageItems)?DataPackageOperation.Copy:DataPackageOperation.None;
        target.Drop+=async (_,args)=>
        {
            if(args.Handled||playerDialog||openingPlayer)return;args.Handled=true;
            try
            {
                var dropped=await args.DataView.GetStorageItemsAsync();
                if(dropped.FirstOrDefault() is Windows.Storage.StorageFolder folder)
                {
                    var path=folder.Path;
                    if(await Task.Run(()=>BluRayMedia.Root(path)) is {} root)await OpenLocalFileAsync(root);
                    return;
                }
                var file=dropped.OfType<Windows.Storage.StorageFile>().FirstOrDefault();if(file==null)return;
                var extension=Path.GetExtension(file.Path).ToLowerInvariant();
                if(new[]{".srt",".ass",".ssa",".sub",".sup",".vtt"}.Contains(extension))
                {if(playerOverlay!=null)await ControlAsync(()=>Engine.AddSubtitleAsync(file.Path));else Notify("播放影片后可载入字幕");}
                else if(LocalMediaScanner.Extensions.Contains(extension))await OpenLocalFileAsync(file.Path);
            }
            catch(Exception ex){ShowError(ex);}
        };
    }
    private async Task PickLocalFileAsync(bool subtitle)
    {
        if(subtitle&&playerOverlay==null)return;
        var playing=playerOverlay!=null;playerDialog=true;ShowVideoForDialog(false);
        Windows.Storage.StorageFile? file=null;
        try
        {
            var picker=new FileOpenPicker();
            foreach(var ext in subtitle?new[]{".srt",".ass",".ssa",".sub",".sup",".vtt"}:LocalMediaScanner.Extensions)picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            file=await picker.PickSingleFileAsync();
        }
        finally{playerDialog=false;if(playing)ShowVideoForDialog(true);}
        if(file==null)return;
        if(subtitle){await ControlAsync(()=>Engine.AddSubtitleAsync(file.Path));TouchPlayer();}
        else await OpenLocalFileAsync(file.Path);
    }
    private async Task CycleAudioAsync()
    {
        var tracks=player.AudioTracks;if(tracks.Count==0)return;
        var index=tracks.ToList().FindIndex(x=>x.Id==Engine.AudioId);
        await player.SelectAudioAsync(tracks[(index+1)%tracks.Count].Id);
    }
    private async Task ToggleSubtitleAsync()
    {
        if(Engine.SubtitleId!="no"){rememberedSubtitle=Engine.SubtitleId;await player.SelectSubtitleAsync(null);return;}
        var track=player.SubtitleTracks.FirstOrDefault(x=>x.Id==rememberedSubtitle)
            ??PlaybackLanguages.Preferred(player.SubtitleTracks,PlaybackLanguages.Resolve(preferences.GetChoice("字幕语言","自动"),selected?.OriginalLanguage),"no");
        if(track!=null)await player.SelectSubtitleAsync(track.Id);
    }
    private async Task ChangeSpeedAsync(double step,bool reset=false)
    {
        await CancelSeekKeyAsync();var current=ReadPlayerNumber("speed");
        await player.SetSpeedAsync(reset?1:Math.Clamp((current>0?current:1)+step,.25,4));
    }
    private bool OverPlayerControl(object? source)
    {
        for(var element=source as DependencyObject;element!=null&&element!=playerOverlay;element=VisualTreeHelper.GetParent(element))
            if(element is ButtonBase or PlayerSeekBar or PlayerValueSlider or TextBox or ComboBox)return true;
        return playerMenu!=null||playerAdvanced!=null||playerDialog;
    }
    private void RegisterPlayerPointerShortcuts()
    {
        RegisterFileDrop(playerOverlay!);
        playerOverlay!.DoubleTapped+=(_,args)=>{if(OverPlayerControl(args.OriginalSource)||openingPlayer)return;args.Handled=true;ToggleFullscreen();TouchPlayer();};
        playerOverlay.PointerWheelChanged+=async (_,args)=>
        {
            if(OverPlayerControl(args.OriginalSource)||openingPlayer)return;
            var delta=args.GetCurrentPoint(playerOverlay).Properties.MouseWheelDelta;if(delta==0)return;
            args.Handled=true;await ChangeKeyboardVolumeAsync(delta>0);
        };
    }
    private Task ShowShortcutsAsync()
    {
        const string keys="Alt + Enter / F11：切换全屏\nCtrl + O：打开影片\nCtrl + Shift + O：载入字幕\nAlt + ← / →：返回 / 前进\n\nSpace / K：播放、暂停\n← / →：快退、快进；长按临时 2 倍速\nShift + ← / →：精确跳转 1 秒\nCtrl + ← / →：快速跳转 30 秒\n↑ / ↓：播放器音量\nM：静音\nHome / End：片头 / 片尾\nPage Up / Page Down：上一章 / 下一章\n, / .：上一帧 / 下一帧\n[ / ]：降低 / 提高 0.25 倍速\nBackspace：恢复正常速度\nShift + Backspace：撤销上次跳转\nA：切换音轨\nS：显示、隐藏字幕\nZ：切换缩放模式\nCtrl + P：画中画\nTab / Ctrl + I：显示、隐藏播放信息\nF1：快捷键\n\n双击画面：切换全屏\n画面上滚轮：播放器音量\n拖入影片 / 字幕文件：打开 / 载入";
        return playerOverlay!=null?PlayerNoticeAsync("快捷键",keys):NoticeAsync("快捷键",keys);
    }
}
