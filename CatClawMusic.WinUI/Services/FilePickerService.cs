using CatClawMusic.Core.Abstractions;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CatClawMusic.WinUI.Services;

/// <summary>Windows 文件选择器；标签/歌词/封面工具共用。</summary>
public sealed class FilePickerService : IFilePickerService
{
    public async Task<string?> PickFileAsync(string[] extensions, string? startPath = null, CancellationToken ct = default)
    {
        var window = App.MainWindow;
        if (window is null) return null;

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
            ViewMode = PickerViewMode.List,
        };
        foreach (string ext in extensions)
            picker.FileTypeFilter.Add(ext.StartsWith('.') ? ext : "." + ext);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
