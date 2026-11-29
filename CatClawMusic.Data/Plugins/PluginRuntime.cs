using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.Data.Plugins;

/// <summary>
/// 插件运行时（注册表 + 生命周期）：扫描已安装插件 → 按需启动（进程/套接字）→ 调用 →
/// 健康检查 → 停止。对齐 Android <c>pluginRegistry()</c> + <c>PluginMusicSource</c> 的组合职责。
///
/// 生命周期策略：**按需启动、跨调用复用**。插件初始化可能起进程/连端口，不能每次搜索都做；
/// 但也不能启动后永不回收 —— 插件崩溃/被卸载时 <see cref="ScanAsync"/> 会清掉失效会话，
/// 下一次 <see cref="StartAsync"/> 重新拉起（进程外插件因此不需要重启整个应用）。
/// </summary>
public sealed class PluginRuntime : IPluginRuntime
{
    private readonly IPluginRegistry _registry;
    private readonly Func<PluginManifest, IPluginTransport> _transportFactory;
    private readonly ConcurrentDictionary<string, PluginSession> _sessions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    /// <summary>DI 用：默认按清单 entrypoint 创建进程/套接字传输。</summary>
    public PluginRuntime(IAppPaths paths, IPluginRegistry registry)
        : this(registry, new PluginTransportFactory().Create)
    {
        ArgumentNullException.ThrowIfNull(paths);
    }

    /// <summary>测试用：注入假传输工厂，不需要真的起进程/端口。</summary>
    public PluginRuntime(IPluginRegistry registry, Func<PluginManifest, IPluginTransport> transportFactory)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
    }

    public IReadOnlyList<PluginDescriptor> Plugins => _registry.Plugins;

    public string? LastError { get; private set; }

    public async Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default)
    {
        IReadOnlyList<PluginDescriptor> descriptors = await _registry.ScanAsync(ct).ConfigureAwait(false);

        var stale = new List<PluginSession>();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach ((string pluginId, PluginSession session) in _sessions)
            {
                PluginDescriptor? descriptor = descriptors.FirstOrDefault(item =>
                    string.Equals(item.Manifest?.Id, pluginId, StringComparison.OrdinalIgnoreCase));
                if (descriptor is null || descriptor.Problem is not null)
                {
                    if (_sessions.TryRemove(pluginId, out PluginSession? removed)) stale.Add(removed);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        foreach (PluginSession session in stale) await DisposeSessionAsync(session).ConfigureAwait(false);
        LastError = null;
        return descriptors;
    }

    public async Task<IPluginHost?> StartAsync(string pluginId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sessions.TryGetValue(pluginId, out PluginSession? existing) && existing.Host.IsInitialized)
                return existing.Host;

            PluginDescriptor? descriptor = _registry.Plugins.FirstOrDefault(item =>
                string.Equals(item.Manifest?.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (descriptor is null)
            {
                LastError = $"未找到插件 {pluginId}（先 ScanAsync）";
                return null;
            }
            if (descriptor.Manifest is null)
            {
                LastError = $"插件 {pluginId} 清单不可用：{descriptor.Problem?.Message}";
                return null;
            }
            if (descriptor.Problem is not null)
            {
                LastError = $"插件 {pluginId} 不可用：{descriptor.Problem.Message}";
                return null;
            }

            PluginManifest manifest = descriptor.Manifest;
            IPluginTransport transport;
            try
            {
                transport = _transportFactory(manifest);
            }
            catch (Exception error)
            {
                LastError = $"插件 {pluginId} 启动失败：{error.Message}";
                return null;
            }

            var channel = new PluginRpcClient(transport, manifest.TimeoutMs);
            var host = new PluginMusicHost(manifest, channel, PluginHostInfo.Platform, PluginHostInfo.Version);
            bool initialized;
            try
            {
                initialized = await host.InitializeAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await channel.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception error)
            {
                LastError = $"插件 {pluginId} 初始化异常：{error.Message}";
                await channel.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            if (!initialized)
            {
                LastError = host.LastError ?? $"插件 {pluginId} 初始化失败";
                await channel.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            if (_sessions.TryRemove(pluginId, out PluginSession? stale))
                await DisposeSessionAsync(stale).ConfigureAwait(false);
            _sessions[pluginId] = new PluginSession(channel, host);
            LastError = null;
            return host;
        }
        finally
        {
            _gate.Release();
        }
    }

    public IPluginHost? GetHost(string pluginId) =>
        !string.IsNullOrWhiteSpace(pluginId) && _sessions.TryGetValue(pluginId, out PluginSession? session)
            ? session.Host
            : null;

    /// <summary>对已启动插件发起一次裸方法调用（诊断/预览用；业务侧优先走 <see cref="GetHost"/> 的强类型方法）。</summary>
    public async Task<PluginRpcResponse?> CallAsync(
        string pluginId,
        string method,
        JsonObject? parameters = null,
        CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(pluginId, out PluginSession? session))
        {
            LastError = $"插件 {pluginId} 未启动";
            return null;
        }
        return await session.Channel.RequestAsync(method, parameters, ct).ConfigureAwait(false);
    }

    public async Task<bool> HealthAsync(string pluginId, CancellationToken ct = default)
    {
        IPluginHost? host = GetHost(pluginId);
        if (host is null)
        {
            LastError = $"插件 {pluginId} 未启动";
            return false;
        }

        bool healthy = await host.HealthAsync(ct).ConfigureAwait(false);
        LastError = healthy ? null : host.LastError;
        return healthy;
    }

    public async Task StopAsync(string pluginId, CancellationToken ct = default)
    {
        if (!_sessions.TryRemove(pluginId, out PluginSession? session)) return;
        await DisposeSessionAsync(session).ConfigureAwait(false);
    }

    public async Task StopAllAsync(CancellationToken ct = default)
    {
        var sessions = new List<PluginSession>();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            sessions.AddRange(_sessions.Values);
            _sessions.Clear();
        }
        finally
        {
            _gate.Release();
        }
        foreach (PluginSession session in sessions) await DisposeSessionAsync(session).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        var sessions = _sessions.Values.ToList();
        _sessions.Clear();
        foreach (PluginSession session in sessions) await DisposeSessionAsync(session).ConfigureAwait(false);
        _gate.Dispose();
    }

    private static async ValueTask DisposeSessionAsync(PluginSession session)
    {
        try
        {
            await session.Host.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 停止失败不阻塞其余插件
        }
    }

    private sealed class PluginSession(PluginRpcClient channel, PluginMusicHost host)
    {
        public PluginRpcClient Channel { get; } = channel;
        public PluginMusicHost Host { get; } = host;
    }
}
