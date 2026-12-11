using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.AI;

namespace CatClawMusic.WinUI.Services;

/// <summary>
/// 聊天附件读取：复用文件选择器挑文本类文件，读盘后按 <see cref="ChatAttachmentRules"/> 规整。
/// 只读单文件、2 MB 上限之外的直接当取消处理，避免把桌面大文件读爆内存。
/// </summary>
public sealed class ChatAttachmentService : IChatAttachmentReader
{
    private const long MaxFileBytes = 2 * 1024 * 1024;

    private readonly IFilePickerService _picker;

    public ChatAttachmentService(IFilePickerService picker)
    {
        _picker = picker;
    }

    public async Task<ChatAttachment?> PickTextAttachmentAsync(CancellationToken ct = default)
    {
        string? path = await _picker
            .PickFileAsync(ChatAttachmentRules.TextExtensions.ToArray(), null, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileBytes) return null;
            string text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return ChatAttachmentRules.Normalize(Path.GetFileName(path), text);
        }
        catch
        {
            return null;
        }
    }
}
