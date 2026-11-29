using CatClawMusic.Core.Abstractions;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Services;

/// <summary>Windows 文件夹选择器；需要把 WinUI 窗口句柄交给 WinRT picker。</summary>
public sealed class FolderPickerService : IFolderPickerService
{
    public async Task<string?> PickFolderAsync(CancellationToken ct = default)
    {
        var window = App.MainWindow;
        if (window is null) return null;

        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
