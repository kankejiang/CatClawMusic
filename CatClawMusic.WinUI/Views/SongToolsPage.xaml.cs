using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using CatClawMusic.Core.VideoExport;
using CatClawMusic.WinUI.Services;
using CatClawMusic.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Views;

public sealed partial class SongToolsPage : Page
{
    public SongToolsPage()
    {
        ViewModel = App.GetService<SongToolsViewModel>();
        InitializeComponent();
    }

    public SongToolsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is SongToolsTarget target)
            await ViewModel.LoadAsync(target);
    }

    /// <summary>在线歌词候选列表点击 → VM 意图（View 不直接改 State）。</summary>
    private void OnCandidateClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricsCandidateRow row) ViewModel.SelectCandidate(row);
    }

    /// <summary>
    /// 系统分享：标题 + 艺术家（+ 本地歌曲文件）。
    /// WinRT 调用留在 View；远程曲/文件不存在时只分享文本。失败静默降级为剪贴板。
    /// </summary>
    private async void OnShareSongClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanShareSong) return;

        string title = ViewModel.ShareSongTitle;
        string text = ViewModel.ShareSongText;
        StorageFile? file = await TryGetShareFileAsync(ViewModel.ShareSongFilePath);

        // 先把文本放剪贴板：分享面板不可用时用户至少能粘贴。
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Clipboard share fallback failed: {ex.Message}");
        }

        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(App.MainWindow!);
            var interop = DataTransferManager.As<IDataTransferManagerInterop>();
            var iid = new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
            interop.GetForWindow(hwnd, ref iid, out IntPtr abi);
            DataTransferManager manager = DataTransferManager.FromAbi(abi);
            manager.DataRequested += (_, args) =>
            {
                args.Request.Data.Properties.Title = title;
                args.Request.Data.Properties.Description = text;
                args.Request.Data.SetText(text);
                if (file is not null) SetShareFile(args.Request.Data, file);
            };
            interop.ShowShareUIForWindow(hwnd);
            ViewModel.SetShareStatus(file is null
                ? "已打开系统分享（仅文本）。"
                : $"已打开系统分享（含文件 {file.Name}）。");
            return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Windows share sheet unavailable: {ex.Message}");
        }

        ViewModel.SetShareStatus("系统分享不可用，歌曲信息已复制到剪贴板。");
    }

    /// <summary>本地文件 → StorageFile；远程曲/文件缺失返回 null（只分享文本）。</summary>
    private static async Task<StorageFile?> TryGetShareFileAsync(string? filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
            return await StorageFile.GetFileFromPathAsync(filePath);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Share file unavailable: {ex.Message}");
            return null;
        }
    }

    // ---------------- 歌词视频导出 ----------------

    /// <summary>
    /// 导出入口：先读歌词建计划（时长/帧数/预估体积），确认后选保存位置，再交给 VM 后台导出。
    /// FileSavePicker / ContentDialog 都留在 View，VM 只持导出状态。
    /// </summary>
    private async void OnExportLyricVideoClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanShareSong) return;

        try
        {
            LyricVideoExportPlan plan = await ViewModel.PlanVideoExportAsync(
                LyricVideoAspect.Portrait9x16, 0, LyricVideoRules.DefaultMaxDurationMs);

            if (!plan.CanExport)
            {
                await ShowVideoInfoAsync("无法导出歌词视频", plan.Error ?? "未知原因");
                return;
            }

            string detail =
                $"画布：{plan.Encoding.Width} × {plan.Encoding.Height}（9:16）· {plan.Encoding.Fps} fps\n" +
                $"时长：{SongToolsViewModel.FormatVideoDuration(plan.Timeline.TotalDurationMs)}" +
                $"（{plan.FrameCount} 帧）\n" +
                $"预估体积：{SongToolsViewModel.FormatVideoBytes(plan.EstimatedBytes)}\n" +
                $"编码：{plan.Encoding.VideoCodec} {plan.Encoding.H264BitrateKbps / 1000} Mbps + " +
                $"{plan.Encoding.AudioCodec} {plan.Encoding.AudioBitrateKbps} kbps\n\n" +
                "导出期间请在应用内等待，可随时取消；成片保存为 MP4。";

            var dialog = new ContentDialog
            {
                Title = "导出歌词视频",
                Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "选择保存位置",
                CloseButtonText = "取消",
                XamlRoot = XamlRoot,
                RequestedTheme = ElementTheme.Dark,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var picker = new FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(plan.FileName),
                DefaultFileExtension = ".mp4",
            };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow!));
            picker.FileTypeChoices.Add("MP4 视频", new List<string> { ".mp4" });

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            ViewModel.ResetVideoExportPanel();
            await ViewModel.StartVideoExportAsync(plan, file.Path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Lyric video export failed: {ex.Message}");
            await ShowVideoInfoAsync("导出失败", ex.Message);
        }
    }

    private void OnCancelVideoExportClick(object sender, RoutedEventArgs e) => ViewModel.CancelVideoExport();

    private void OnOpenVideoFolderClick(object sender, RoutedEventArgs e)
    {
        string path = ViewModel.VideoExportPath;
        if (path.Length == 0) return;

        try
        {
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Open video folder failed: {ex.Message}");
        }
    }

    private async Task ShowVideoInfoAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "知道了",
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
        };
        await dialog.ShowAsync();
    }

    private static void SetShareFile(DataPackage data, StorageFile file)
    {
        string extension = Path.GetExtension(file.Name);
        if (!string.IsNullOrWhiteSpace(extension)) data.Properties.FileTypes.Add(extension);
        data.SetStorageItems(new List<IStorageItem> { file });
    }

    /// <summary>
    /// WinUI 3 桌面窗口的 DataTransferManager 需要经过 IDataTransferManagerInterop；
    /// 直接 GetForCurrentView 在桌面宿主没有 CoreWindow 会失败。
    /// </summary>
    [ComImport]
    [Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        void GetForWindow(IntPtr appWindow, ref Guid riid, out IntPtr dataTransferManager);
        void ShowShareUIForWindow(IntPtr appWindow);
    }
}
