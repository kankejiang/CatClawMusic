using CatClawMusic.Core.Settings;

namespace CatClawMusic.Core.Abstractions;

/// <summary>设置读取/保存。实现放 Data（JSON 文件）；ViewModel 只见接口。</summary>
public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}
