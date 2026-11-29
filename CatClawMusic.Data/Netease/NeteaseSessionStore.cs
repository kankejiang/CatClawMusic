using System.Text.Json;
using CatClawMusic.Core.Abstractions;

namespace CatClawMusic.Data.Netease;

public sealed record NeteaseSession(
    string Cookie,
    string? UserId,
    string? Nickname,
    string Quality = "Exhigh");

/// <summary>登录态只保存在本机数据目录，不进备份包、不写日志。</summary>
public sealed class NeteaseSessionStore(IAppPaths paths)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string FilePath => Path.Combine(paths.DataDirectory, "netease-session.json");

    public async Task<NeteaseSession?> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return null;
            string text = await File.ReadAllTextAsync(FilePath, ct).ConfigureAwait(false);
            var session = JsonSerializer.Deserialize<NeteaseSession>(text);
            return session is { Cookie.Length: > 0 } ? session : null;
        }
        catch (Exception) when (ct.IsCancellationRequested is false)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(NeteaseSession session, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(paths.DataDirectory);
            string temp = FilePath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllTextAsync(
                    temp,
                    JsonSerializer.Serialize(session),
                    ct).ConfigureAwait(false);
                File.Move(temp, FilePath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 临时文件清理失败不阻断登录 */ }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        finally
        {
            _gate.Release();
        }
    }
}
