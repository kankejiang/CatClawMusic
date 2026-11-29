using System.Text.Json;
using System.Text.Json.Serialization;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Settings;

namespace CatClawMusic.Data.Settings;

/// <summary>JSON 设置存储：原子写盘（临时文件 + Move 覆盖），损坏时回退默认值。</summary>
public sealed class JsonSettingsStore(IAppPaths paths) : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(paths.SettingsPath)) return new AppSettings();
            try
            {
                await using var stream = File.OpenRead(paths.SettingsPath);
                var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, Options, ct)
                    .ConfigureAwait(false);
                return settings ?? new AppSettings();
            }
            catch (JsonException)
            {
                return new AppSettings();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(paths.SettingsPath)!);
            string temp = paths.SettingsPath + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, settings, Options, ct).ConfigureAwait(false);
            }
            File.Move(temp, paths.SettingsPath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
