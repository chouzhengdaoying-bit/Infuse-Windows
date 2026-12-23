using System.Runtime.InteropServices;
using Luma.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Luma.App;

public sealed partial class MainWindow
{
    private DataTransferManager? shareManager;
    private MediaShare? shareRequest;

    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        nint GetForWindow(nint window, in Guid iid);
        void ShowShareUIForWindow(nint window);
    }

    private async Task ShareMediaAsync(MediaItem item)
    {
        var entry = MediaShare.Create(item, preferences.GetToggle("隐藏剧透",false), UiStrings.Get("未命名视频"));
        var preview = TextRaw(entry.Text, 16);
        preview.TextWrapping = TextWrapping.Wrap;
        preview.IsTextSelectionEnabled = true;
        var dialog = new ContentDialog
        {
            XamlRoot = shell.XamlRoot, RequestedTheme = shell.RequestedTheme,
            FontFamily = UiTheme.TextFont, Title = UiStrings.Get("分享影片信息"), Content = preview,
            PrimaryButtonText = UiStrings.Get("分享"), SecondaryButtonText = UiStrings.Get("复制"),
            CloseButtonText = UiStrings.Get("取消")
        };
        var choice = await ShowGlassDialogAsync(dialog);
        if (choice == ContentDialogResult.None || shutdownRunning) return;
        try
        {
            if (choice == ContentDialogResult.Secondary)
            {
                var data = new DataPackage();
                data.SetText(entry.Text);
                Clipboard.SetContent(data);
                Notify("已复制影片信息");
                return;
            }
            var interop = BindShareManager(out var hwnd);
            shareRequest = entry;
            interop.ShowShareUIForWindow(hwnd);
        }
        catch (Exception)
        {
            ReleaseShareManager();
            Notify(choice == ContentDialogResult.Secondary ? "无法访问剪贴板，请重试" : "无法打开系统分享，请选择复制");
        }
    }

    private IDataTransferManagerInterop BindShareManager(out nint hwnd)
    {
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var interop = DataTransferManager.As<IDataTransferManagerInterop>();
        if (shareManager != null) return interop;
        var instance = interop.GetForWindow(hwnd, new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C"));
        try
        {
            shareManager = WinRT.MarshalInterface<DataTransferManager>.FromAbi(instance);
            shareManager.DataRequested += OnShareDataRequested;
        }
        finally { if (instance != 0) Marshal.Release(instance); }
        return interop;
    }

    private void OnShareDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        if (shareRequest is not { } entry || shutdownRunning) return;
        var data = args.Request.Data;
        data.Properties.Title = entry.Title;
        data.SetText(entry.Text);
        if (entry.PublicLink != null) data.SetWebLink(entry.PublicLink);
    }

    private void ReleaseShareManager()
    {
        shareRequest = null;
        if (shareManager is not { } manager) return;
        shareManager = null;
        manager.DataRequested -= OnShareDataRequested;
    }
}
