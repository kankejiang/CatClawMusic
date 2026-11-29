using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Plugins;
using CatClawMusic.Data;
using CatClawMusic.Data.Plugins;
using Xunit;

namespace CatClawMusic.Tests.Data;

/// <summary>
/// 插件宿主 Data 层测试：RPC 客户端（串行/超时/坏帧/传输异常）、进程与套接字传输、
/// 插件主机能力门禁、运行时扫描/启动/健康/停止、安装器（含路径穿越拒绝）、
/// 目录客户端（默认关闭/摘要校验）、插件歌词源适配器。全程不联网（只在 loopback 起测试服务）。
/// </summary>
public sealed class PluginHostTests
{
    // ── 公共构造 ────────────────────────────────────────────────────────────

    private static PluginManifest Manifest(
        string id = "demo",
        string name = "Demo",
        IReadOnlyList<string>? capabilities = null,
        string entrypoint = "echo plugin",
        int timeoutMs = 2_000) => new(
        ProtocolVersion: PluginProtocol.Version,
        Id: id,
        Name: name,
        Version: "1.0.0",
        Platforms: Array.Empty<string>(),
        Capabilities: capabilities ?? Array.Empty<string>(),
        Entrypoint: entrypoint,
        TimeoutMs: timeoutMs);

    private static PluginRpcSong Song(string id = "1", string title = "歌", string artist = "艺人") => new(
        Id: id,
        Platform: "demo",
        Title: title,
        Artist: artist,
        Album: "",
        DurationMs: 1_000);

    /// <summary>按请求行分发响应的假传输；可同步或异步，用于测并发/超时。</summary>
    private sealed class ScriptedTransport : IPluginTransport
    {
        private readonly Func<string, Task<string>> _handler;
        private readonly object _sync = new();

        public ScriptedTransport(Func<string, Task<string>> handler) => _handler = handler;

        public ScriptedTransport(Func<string, string> handler)
            : this(line => Task.FromResult(handler(line)))
        {
        }

        public List<string> Requests { get; } = new();
        public int ExchangeCount { get; private set; }
        public int MaxConcurrent { get; private set; }
        private int _current;

        public bool IsAlive => true;

        public async Task<string> ExchangeAsync(string requestLine, CancellationToken ct = default)
        {
            lock (_sync)
            {
                Requests.Add(requestLine);
                ExchangeCount++;
                int now = Interlocked.Increment(ref _current);
                MaxConcurrent = Math.Max(MaxConcurrent, now);
            }
            try
            {
                return await _handler(requestLine).WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ScriptedTransport RpcTransport(Func<PluginRpcRequest, JsonNode?> resultFor) => new(line =>
    {
        PluginRpcRequest? request = PluginProtocol.DecodeRequest(line);
        if (request is null) return "not a request";
        JsonNode? result = resultFor(request);
        return result is null
            ? PluginProtocol.EncodeError(request.Id, PluginProtocol.ErrMethodNotFound, "no method", retryable: false)
            : PluginProtocol.EncodeResult(request.Id, result);
    });

    private sealed class FakePluginProcess : IPluginProcess
    {
        private readonly Queue<string?> _lines;

        public FakePluginProcess(params string?[] lines) => _lines = new Queue<string?>(lines);

        public int Writes { get; private set; }
        public bool Killed { get; private set; }
        public bool AliveFlag { get; set; } = true;

        public bool Alive => AliveFlag && !Killed;
        public string? LastErrorLine => null;

        public Task WriteLineAsync(string line, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public async Task<string?> ReadLineAsync(int budgetMs, CancellationToken ct = default)
        {
            if (_lines.Count > 0) return _lines.Dequeue();
            try
            {
                await Task.Delay(Math.Min(Math.Max(1, budgetMs), 60), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 取消：按读不到处理
            }
            return null;
        }

        public void Kill() => Killed = true;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRegistry(params PluginDescriptor[] plugins) : IPluginRegistry
    {
        private readonly IReadOnlyList<PluginDescriptor> _plugins = plugins;

        public IReadOnlyList<PluginDescriptor> Plugins => _plugins;

        public Task<IReadOnlyList<PluginDescriptor>> ScanAsync(CancellationToken ct = default) =>
            Task.FromResult(_plugins);
    }

    private sealed class FakePluginHost : IPluginHost
    {
        public PluginManifest Manifest { get; init; } = Manifest(capabilities: new[] { "search", "lyrics" });
        public bool IsInitialized { get; init; } = true;
        public string? LastError => null;

        public List<PluginRpcSong> SearchResults { get; } = new();
        public string? LyricsText { get; set; }
        public int SearchCalls { get; private set; }
        public int LyricsCalls { get; private set; }

        public bool Supports(string capability) =>
            Manifest.Capabilities.Count == 0 ||
            Manifest.Capabilities.Contains(capability, StringComparer.OrdinalIgnoreCase);

        public Task<bool> InitializeAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> HealthAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<IReadOnlyList<PluginRpcSong>> SearchAsync(
            string keyword,
            int page = PluginPayloads.FirstPage,
            int pageSize = PluginPayloads.DefaultSearchPageSize,
            CancellationToken ct = default)
        {
            SearchCalls++;
            return Task.FromResult<IReadOnlyList<PluginRpcSong>>(SearchResults);
        }

        public Task<string?> GetPlayUrlAsync(PluginRpcSong song, int quality = 0, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<PluginPayloads.LyricsStreams?> GetLyricsAsync(
            PluginRpcSong song,
            CancellationToken ct = default)
        {
            LyricsCalls++;
            PluginPayloads.LyricsStreams? streams = string.IsNullOrWhiteSpace(LyricsText)
                ? null
                : new PluginPayloads.LyricsStreams(LyricsText, null, null);
            return Task.FromResult(streams);
        }

        public Task<IReadOnlyList<PluginPayloads.PluginRpcPlaylist>> GetPlaylistsAsync(
            string? category = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PluginPayloads.PluginRpcPlaylist>>(
                Array.Empty<PluginPayloads.PluginRpcPlaylist>());

        public Task<IReadOnlyList<PluginRpcSong>> GetPlaylistSongsAsync(
            string playlistId,
            int page = PluginPayloads.FirstPage,
            int pageSize = PluginPayloads.DefaultPlaylistPageSize,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PluginRpcSong>>(Array.Empty<PluginRpcSong>());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static string TempRoot(string prefix) => TestPaths.TempDirectory(prefix);

    private static void Cleanup(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception)
        {
            // 测试清理失败不影响结果
        }
    }

    private static MemoryStream BuildZip(params (string Name, string? Text, byte[]? Bytes)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string? text, byte[]? bytes) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(name);
                using Stream output = entry.Open();
                byte[] payload = text is not null ? Encoding.UTF8.GetBytes(text) : bytes ?? Array.Empty<byte>();
                output.Write(payload);
            }
        }
        stream.Position = 0;
        return stream;
    }

    // ── RPC 客户端 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task RpcClientRoundTripsAndEchoesId()
    {
        ScriptedTransport transport = RpcTransport(request => new JsonObject
        {
            ["ok"] = true,
            ["method"] = request.Method,
        });
        await using var client = new PluginRpcClient(transport, timeoutMs: 2_000);

        PluginRpcResponse response = await client.RequestAsync(
            PluginProtocol.MethodSearch,
            new JsonObject { ["keyword"] = "周杰伦" });

        Assert.False(response.IsError);
        Assert.Equal(1, response.Id);
        Assert.True(response.Result!["ok"]!.GetValue<bool>());
        PluginRpcRequest sent = PluginProtocol.DecodeRequest(Assert.Single(transport.Requests))!;
        Assert.Equal(PluginProtocol.MethodSearch, sent.Method);
        Assert.Equal("周杰伦", sent.Params["keyword"]!.GetValue<string>());
    }

    [Fact]
    public async Task RpcClientSerializesConcurrentCalls()
    {
        var transport = new ScriptedTransport(async line =>
        {
            await Task.Delay(20).ConfigureAwait(false);
            PluginRpcRequest request = PluginProtocol.DecodeRequest(line)!;
            return PluginProtocol.EncodeResult(request.Id, new JsonObject { ["id"] = request.Id });
        });
        await using var client = new PluginRpcClient(transport, timeoutMs: 5_000);

        Task<PluginRpcResponse>[] calls = Enumerable.Range(0, 4)
            .Select(index => client.RequestAsync("search", new JsonObject { ["keyword"] = index.ToString() }))
            .ToArray();
        PluginRpcResponse[] responses = await Task.WhenAll(calls);

        // 单插件内必须串行：并发负担不推给插件作者。
        Assert.Equal(1, transport.MaxConcurrent);
        Assert.Equal(4, responses.Select(response => response.Id).Distinct().Count());
        Assert.All(responses, response => Assert.False(response.IsError));
    }

    [Fact]
    public async Task RpcClientTimeoutBecomesRetryableError()
    {
        var transport = new ScriptedTransport(async _ =>
        {
            await Task.Delay(500).ConfigureAwait(false);
            return "{}";
        });
        await using var client = new PluginRpcClient(transport, timeoutMs: 50);

        PluginRpcResponse response = await client.RequestAsync(PluginProtocol.MethodInitialize);

        Assert.True(response.IsError);
        Assert.True(response.Retryable);
        Assert.Contains("无响应", response.ErrorMessage);
    }

    [Fact]
    public async Task RpcClientBadFrameBecomesParseError()
    {
        var transport = new ScriptedTransport(_ => "这不是 JSON");
        await using var client = new PluginRpcClient(transport, timeoutMs: 2_000);

        PluginRpcResponse response = await client.RequestAsync(PluginProtocol.MethodInitialize);

        Assert.True(response.IsError);
        Assert.Equal(PluginProtocol.ErrParse, response.ErrorCode);
        Assert.False(response.Retryable);
        Assert.Contains("合法报文", response.ErrorMessage);
    }

    [Fact]
    public async Task RpcClientTransportFailureBecomesRetryableError()
    {
        var transport = new ScriptedTransport((Func<string, string>)(_ => throw new IOException("管道炸了")));
        await using var client = new PluginRpcClient(transport, timeoutMs: 2_000);

        PluginRpcResponse response = await client.RequestAsync(PluginProtocol.MethodInitialize);

        Assert.True(response.IsError);
        Assert.True(response.Retryable);
        Assert.Contains("通信失败", response.ErrorMessage);
    }

    // ── 插件主机 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task HostNegotiatesProtocolAndRejectsMismatch()
    {
        ScriptedTransport ok = RpcTransport(request =>
            request.Method == PluginProtocol.MethodInitialize ? new JsonObject { ["protocol"] = 2 } : null);
        await using (var host = new PluginMusicHost(Manifest(), new PluginRpcClient(ok, 2_000)))
        {
            Assert.True(await host.InitializeAsync());
            Assert.True(host.IsInitialized);
            Assert.Null(host.LastError);
        }

        ScriptedTransport mismatch = RpcTransport(_ => new JsonObject { ["protocol"] = 1 });
        await using (var host = new PluginMusicHost(Manifest(), new PluginRpcClient(mismatch, 2_000)))
        {
            Assert.False(await host.InitializeAsync());
            Assert.False(host.IsInitialized);
            Assert.Contains("协议版本 1", host.LastError);
        }

        var failing = new ScriptedTransport(line =>
        {
            PluginRpcRequest request = PluginProtocol.DecodeRequest(line)!;
            return PluginProtocol.EncodeError(request.Id, PluginProtocol.ErrInvalidParams, "坏参数");
        });
        await using (var host = new PluginMusicHost(Manifest(), new PluginRpcClient(failing, 2_000)))
        {
            Assert.False(await host.InitializeAsync());
            Assert.Contains("坏参数", host.LastError);
        }
    }

    [Fact]
    public async Task HostGatesCallsByDeclaredCapabilities()
    {
        ScriptedTransport transport = RpcTransport(request =>
            request.Method == PluginProtocol.MethodInitialize ? new JsonObject { ["protocol"] = 2 } : null);
        var manifest = Manifest(capabilities: new[] { "search" });
        await using var host = new PluginMusicHost(manifest, new PluginRpcClient(transport, 2_000));
        Assert.True(await host.InitializeAsync());
        int afterInitialize = transport.ExchangeCount;

        Assert.True(host.Supports("search"));
        Assert.False(host.Supports("lyrics"));
        Assert.Null(await host.GetLyricsAsync(Song()));
        Assert.Empty(await host.GetPlaylistsAsync());
        // 能力没声明就不发请求（不是发出去再空手而归）
        Assert.Equal(afterInitialize, transport.ExchangeCount);
    }

    [Fact]
    public async Task HostSearchParsesBareAndWrappedArrays()
    {
        var bare = new ScriptedTransport(line =>
        {
            PluginRpcRequest request = PluginProtocol.DecodeRequest(line)!;
            return PluginProtocol.EncodeResult(request.Id, new JsonArray(Song("1").ToJson()));
        });
        await using (var host = new PluginMusicHost(Manifest(), new PluginRpcClient(bare, 2_000)))
        {
            IReadOnlyList<PluginRpcSong> songs = await host.SearchAsync("x");
            Assert.Single(songs);
            Assert.Equal("1", songs[0].Id);
        }

        var wrapped = new ScriptedTransport(line =>
        {
            PluginRpcRequest request = PluginProtocol.DecodeRequest(line)!;
            return PluginProtocol.EncodeResult(
                request.Id,
                new JsonObject { ["songs"] = new JsonArray(Song("2").ToJson()) });
        });
        await using (var host = new PluginMusicHost(Manifest(), new PluginRpcClient(wrapped, 2_000)))
        {
            PluginRpcSong song = Assert.Single(await host.SearchAsync("x"));
            Assert.Equal("2", song.Id);
        }
    }

    [Fact]
    public async Task HostPlayUrlLyricsAndPlaylists()
    {
        ScriptedTransport transport = RpcTransport(request => request.Method switch
        {
            PluginProtocol.MethodGetPlayUrl => JsonValue.Create("https://cdn/1.mp3"),
            PluginProtocol.MethodGetLyrics => new JsonObject { ["lrc"] = "[00:01.00]词" },
            PluginProtocol.MethodGetPlaylists => new JsonArray(
                new JsonObject { ["id"] = "p1", ["name"] = "歌单", ["count"] = 2 }),
            _ => null,
        });
        await using var host = new PluginMusicHost(
            Manifest(capabilities: new[] { "play", "lyrics", "playlist" }),
            new PluginRpcClient(transport, 2_000));

        Assert.Equal("https://cdn/1.mp3", await host.GetPlayUrlAsync(Song()));
        Assert.Equal("[00:01.00]词", (await host.GetLyricsAsync(Song()))!.Lrc);
        PluginPayloads.PluginRpcPlaylist playlist = Assert.Single(await host.GetPlaylistsAsync());
        Assert.Equal("p1", playlist.Id);
        Assert.Equal(2, playlist.Count);
    }

    // ── 运行时 ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task RuntimeStartsScannedPluginWithInjectedTransport()
    {
        ScriptedTransport transport = RpcTransport(request => request.Method switch
        {
            PluginProtocol.MethodInitialize => new JsonObject { ["protocol"] = 2 },
            PluginProtocol.MethodSearch => new JsonArray(Song("7").ToJson()),
            _ => null,
        });
        var registry = new FakeRegistry(new PluginDescriptor("demo", Manifest(), null));
        await using var runtime = new PluginRuntime(registry, _ => transport);

        IReadOnlyList<PluginDescriptor> scanned = await runtime.ScanAsync();
        Assert.Single(scanned);

        IPluginHost? host = await runtime.StartAsync("demo");
        Assert.NotNull(host);
        Assert.True(host!.IsInitialized);
        Assert.Same(host, runtime.GetHost("demo"));

        PluginRpcSong song = Assert.Single(await host.SearchAsync("x"));
        Assert.Equal("7", song.Id);

        PluginRpcResponse? raw = await runtime.CallAsync("demo", PluginProtocol.MethodSearch, new JsonObject
        {
            ["keyword"] = "x",
        });
        Assert.NotNull(raw);
        Assert.False(raw!.IsError);

        Assert.True(await runtime.HealthAsync("demo"));

        await runtime.StopAsync("demo");
        Assert.Null(runtime.GetHost("demo"));
        Assert.Null(await runtime.CallAsync("demo", PluginProtocol.MethodSearch));
        Assert.Contains("未启动", runtime.LastError);
    }

    [Fact]
    public async Task RuntimeExplainsUnavailablePlugins()
    {
        var registry = new FakeRegistry(
            new PluginDescriptor("demo", Manifest(), new ManifestProblem("host", "需要宿主 9.0 及以上")));
        await using var runtime = new PluginRuntime(registry, _ => new ScriptedTransport(_ => "{}"));

        Assert.Null(await runtime.StartAsync("demo"));
        Assert.Contains("需要宿主 9.0", runtime.LastError);

        Assert.Null(await runtime.StartAsync("missing"));
        Assert.Contains("未找到", runtime.LastError);
    }

    [Fact]
    public async Task RuntimeScansRealRegistryAndStartsInjectedTransport()
    {
        string root = TempRoot("plugin-runtime");
        var paths = new AppPaths(root);
        try
        {
            string pluginsRoot = Path.Combine(paths.DataDirectory, PluginDirectoryRules.PluginsDirectoryName);
            Directory.CreateDirectory(Path.Combine(pluginsRoot, "demo"));
            File.WriteAllText(
                Path.Combine(pluginsRoot, "demo", PluginDirectoryRules.ManifestFileName),
                """{"protocolVersion":2,"id":"demo","name":"Demo","version":"1.0.0","capabilities":["search"],"entrypoint":"echo plugin"}""");
            Directory.CreateDirectory(Path.Combine(pluginsRoot, "broken"));
            File.WriteAllText(
                Path.Combine(pluginsRoot, "broken", PluginDirectoryRules.ManifestFileName),
                "not json");
            Directory.CreateDirectory(Path.Combine(pluginsRoot, PluginDirectoryRules.StagingPrefix + "ignored"));
            File.WriteAllText(
                Path.Combine(pluginsRoot, PluginDirectoryRules.StagingPrefix + "ignored", PluginDirectoryRules.ManifestFileName),
                "{}");

            var registry = new PluginRegistry(paths);
            ScriptedTransport transport = RpcTransport(request => request.Method switch
            {
                PluginProtocol.MethodInitialize => new JsonObject { ["protocol"] = 2 },
                PluginProtocol.MethodSearch => new JsonArray(Song("9").ToJson()),
                _ => null,
            });
            await using var runtime = new PluginRuntime(registry, _ => transport);

            IReadOnlyList<PluginDescriptor> plugins = await runtime.ScanAsync();
            Assert.Equal(2, plugins.Count); // 临时目录不算插件
            Assert.Equal("demo", plugins[0].Manifest!.Id);
            Assert.Null(plugins[0].Problem);
            Assert.Equal("malformed", plugins[1].Problem!.Code);

            IPluginHost? host = await runtime.StartAsync("demo");
            Assert.NotNull(host);
            Assert.Equal("9", Assert.Single(await host!.SearchAsync("x")).Id);
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 进程传输 ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessTransportRetriesAfterProcessDeath()
    {
        int spawns = 0;
        var first = new FakePluginProcess { AliveFlag = false };
        var second = new FakePluginProcess("""{"protocol":2,"id":1,"result":2}""");
        await using var transport = new ProcessPluginTransport(
            () => ++spawns == 1 ? first : second,
            timeoutMs: 100);

        string response = await transport.ExchangeAsync("""{"id":1}""");

        Assert.Equal("""{"protocol":2,"id":1,"result":2}""", response);
        Assert.Equal(2, spawns);
        Assert.True(first.Killed);
    }

    [Fact]
    public async Task ProcessTransportFailsAfterTwoSilentAttempts()
    {
        int spawns = 0;
        var processes = new List<FakePluginProcess>();
        await using var transport = new ProcessPluginTransport(
            () =>
            {
                spawns++;
                var process = new FakePluginProcess();
                processes.Add(process);
                return process;
            },
            timeoutMs: 30);

        await Assert.ThrowsAsync<IOException>(() => transport.ExchangeAsync("{}"));

        Assert.Equal(2, spawns);
        Assert.All(processes, process => Assert.True(process.Killed));
        Assert.False(transport.IsAlive);
    }

    [Fact]
    public async Task ProcessTransportReportsSpawnFailure()
    {
        await using var transport = new ProcessPluginTransport(
            () => throw new InvalidOperationException("找不到可执行文件"),
            timeoutMs: 100);

        IOException error = await Assert.ThrowsAsync<IOException>(() => transport.ExchangeAsync("{}"));
        Assert.Contains("启动失败", error.Message);
        Assert.Contains("找不到可执行文件", error.Message);
    }

    [Fact]
    public async Task ShellProcessRunsRealCommand()
    {
        // 真实 System.Diagnostics.Process + shell：证明进程传输在真机上确实能起进程、读回一行。
        await using var process = new ShellPluginProcess("echo plugin-ready");
        string? line = await process.ReadLineAsync(5_000);
        Assert.Equal("plugin-ready", line?.Trim());
    }

    // ── 套接字传输 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SocketTransportRoundTripsAndReassemblesChunkedFrames()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        const string expected = """{"protocol":2,"id":1,"result":"ok"}""";

        Task server = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            await using NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            string? request = await reader.ReadLineAsync();
            Assert.NotNull(request);

            // 故意把一帧切成两半写：验证 FrameDecoder 的粘包/半包处理
            byte[] payload = Encoding.UTF8.GetBytes(expected + "\n");
            await stream.WriteAsync(payload.AsMemory(0, 7));
            await stream.FlushAsync();
            await Task.Delay(20);
            await stream.WriteAsync(payload.AsMemory(7));
            await stream.FlushAsync();
        });

        await using var transport = new SocketPluginTransport("127.0.0.1", port, timeoutMs: 2_000);
        string response = await transport.ExchangeAsync("""{"id":1}""" + "\n");
        Assert.Equal(expected, response);
        await server;
    }

    [Fact]
    public async Task SocketTransportFailsWhenServerCloses()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task server = Task.Run(async () =>
        {
            for (int index = 0; index < 2; index++)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                client.Close();
            }
        });

        await using var transport = new SocketPluginTransport("127.0.0.1", port, timeoutMs: 500);
        await Assert.ThrowsAsync<IOException>(() => transport.ExchangeAsync("{}"));
        await server;
    }

    // ── 安装器 ──────────────────────────────────────────────────────────────

    private const string ValidManifestJson =
        """{"protocolVersion":2,"id":"demo","name":"Demo","version":"1.0.0","entrypoint":"demo.exe"}""";

    [Fact]
    public async Task InstallerExtractsValidPluginAndUninstallRemovesIt()
    {
        string root = TempRoot("plugin-install");
        var paths = new AppPaths(root);
        try
        {
            var installer = new PluginInstaller(paths);
            using MemoryStream zip = BuildZip(
                ("plugin.json", ValidManifestJson, null),
                ("demo.exe", null, new byte[] { 1, 2, 3 }),
                ("assets/banner.png", null, new byte[] { 9 }));
            PluginInstallResult result = await installer.InstallAsync(zip);

            Assert.True(result.IsSuccess);
            Assert.Equal("demo", result.PluginId);
            string pluginDir = Path.Combine(installer.PluginsRoot, "demo");
            Assert.True(File.Exists(Path.Combine(pluginDir, "plugin.json")));
            Assert.True(File.Exists(Path.Combine(pluginDir, "demo.exe")));
            Assert.True(File.Exists(Path.Combine(pluginDir, "assets", "banner.png")));

            Assert.True(installer.Uninstall("demo"));
            Assert.False(Directory.Exists(pluginDir));
            Assert.False(installer.Uninstall("demo"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task InstallerRejectsPathTraversalAndAbsolutePaths()
    {
        string root = TempRoot("plugin-evil");
        var paths = new AppPaths(root);
        try
        {
            var installer = new PluginInstaller(paths);

            using (MemoryStream traversal = BuildZip(("../evil.json", "{}", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(traversal);
                Assert.Equal(PluginInstallStatus.Rejected, result.Status);
                Assert.Contains("非法路径", result.Message);
            }
            using (MemoryStream absolute = BuildZip(("/evil.json", "{}", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(absolute);
                Assert.Equal(PluginInstallStatus.Rejected, result.Status);
            }
            using (MemoryStream drive = BuildZip(("C:\\evil.json", "{}", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(drive);
                Assert.Equal(PluginInstallStatus.Rejected, result.Status);
            }
            Assert.False(File.Exists(Path.Combine(paths.DataDirectory, "evil.json")));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task InstallerRejectsInvalidPackages()
    {
        string root = TempRoot("plugin-invalid");
        var paths = new AppPaths(root);
        try
        {
            var installer = new PluginInstaller(paths);

            using (MemoryStream missing = BuildZip(("readme.txt", "no manifest", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(missing);
                Assert.Equal(PluginInstallStatus.Invalid, result.Status);
                Assert.Contains("plugin.json", result.Message);
            }
            using (MemoryStream broken = BuildZip(("plugin.json", "not json", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(broken);
                Assert.Equal(PluginInstallStatus.Invalid, result.Status);
                Assert.Contains("无法解析", result.Message);
            }
            using (MemoryStream wrongProtocol = BuildZip(
                       ("plugin.json", """{"protocolVersion":3,"id":"demo","name":"D","version":"1.0","entrypoint":"x"}""", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(wrongProtocol);
                Assert.Equal(PluginInstallStatus.Invalid, result.Status);
                Assert.Contains("协议版本 3", result.Message);
            }
            using (MemoryStream noEntry = BuildZip(
                       ("plugin.json", """{"protocolVersion":2,"id":"demo","name":"D","version":"1.0"}""", null)))
            {
                PluginInstallResult result = await installer.InstallAsync(noEntry);
                Assert.Equal(PluginInstallStatus.Invalid, result.Status);
                Assert.Contains("entrypoint", result.Message);
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task InstallerReplacesExistingInstallAndSkipsUnknownExtensions()
    {
        string root = TempRoot("plugin-replace");
        var paths = new AppPaths(root);
        try
        {
            var installer = new PluginInstaller(paths);
            using (MemoryStream first = BuildZip(
                       ("plugin.json", ValidManifestJson, null),
                       ("old.exe", null, new byte[] { 1 }),
                       ("evil.msi", null, new byte[] { 2 })))
            {
                Assert.True((await installer.InstallAsync(first)).IsSuccess);
            }
            string pluginDir = Path.Combine(installer.PluginsRoot, "demo");
            Assert.True(File.Exists(Path.Combine(pluginDir, "old.exe")));
            Assert.False(File.Exists(Path.Combine(pluginDir, "evil.msi"))); // 未允许的扩展名跳过

            using (MemoryStream second = BuildZip(
                       ("plugin.json", ValidManifestJson, null),
                       ("new.exe", null, new byte[] { 3 })))
            {
                Assert.True((await installer.InstallAsync(second)).IsSuccess);
            }
            Assert.False(File.Exists(Path.Combine(pluginDir, "old.exe"))); // 旧安装整体替换
            Assert.True(File.Exists(Path.Combine(pluginDir, "new.exe")));
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ── 目录客户端（默认关闭，不联网） ──────────────────────────────────────

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _handler = handler;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return _handler(request);
        }
    }

    [Fact]
    public async Task CatalogClientDisabledMakesNoRequests()
    {
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("未启用时不应发起请求"));
        using var http = new HttpClient(handler);
        var client = new PluginCatalogClient(http, enabled: false);

        CatalogResult fetch = await client.FetchCatalogAsync("https://example.com/catalog.json");
        Assert.False(fetch.IsSuccess);
        Assert.Contains("未启用", fetch.Error);

        PluginDownloadOutcome download = await client.DownloadAsync(
            new CatalogPlugin("a", "A", 1, "1.0", 5, 1, "https://example.com/a.zip", "", 0, ""));
        Assert.False(download.IsSuccess);

        Assert.Null(await client.FetchMarketIndexAsync());
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task CatalogClientFetchesCatalogAndVerifiesDownloads()
    {
        byte[] package = Encoding.UTF8.GetBytes("fake-plugin-package");
        string sha = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant();
        const string catalogTemplate = """
        {"schemaVersion":1,"plugins":[
          {"id":"demo","name":"Demo","versionCode":1,"versionName":"1.0","minHostApiVersion":1,
           "downloadUrl":"https://example.com/demo.zip","sha256":"PLACEHOLDER","size":19}]}
        """;
        string catalogJson = catalogTemplate.Replace("PLACEHOLDER", sha);

        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("catalog.json"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(catalogJson, Encoding.UTF8, "application/json"),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(package),
            });
        });
        using var http = new HttpClient(handler);
        var client = new PluginCatalogClient(http, enabled: true, timeout: TimeSpan.FromSeconds(5), hostApiVersion: 5);

        CatalogResult catalog = await client.FetchCatalogAsync("https://example.com/catalog.json");
        Assert.True(catalog.IsSuccess);
        CatalogPlugin plugin = Assert.Single(catalog.Plugins);
        Assert.Equal(sha, plugin.Sha256);

        PluginDownloadOutcome download = await client.DownloadAsync(plugin);
        Assert.True(download.IsSuccess);
        Assert.True(download.Verified);
        Assert.Equal(package, download.Bytes);

        // 摘要不匹配必须拒绝（包在传输中被改过或上游挂错文件）
        var tampered = new CatalogPlugin("demo", "Demo", 1, "1.0", 5, 1, plugin.DownloadUrl,
            new string('0', 64), 19, "");
        PluginDownloadOutcome mismatch = await client.DownloadAsync(tampered);
        Assert.False(mismatch.IsSuccess);
        Assert.Contains("摘要", mismatch.Message);
    }

    [Fact]
    public async Task CatalogClientRejectsNonHttpUrl()
    {
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("不应发起请求"));
        using var http = new HttpClient(handler);
        var client = new PluginCatalogClient(http, enabled: true);

        CatalogResult result = await client.FetchCatalogAsync("file:///c:/catalog.json");
        Assert.False(result.IsSuccess);
        Assert.Contains("http", result.Error);
        Assert.Equal(0, handler.Requests);
    }

    // ── 插件歌词源适配器 ────────────────────────────────────────────────────

    [Fact]
    public async Task SourceAdapterConvertsSyncedLyricsToCandidate()
    {
        var host = new FakePluginHost
        {
            Manifest = Manifest(id: "plug", name: "插件源", capabilities: new[] { "search", "lyrics" }),
        };
        host.SearchResults.Add(new PluginRpcSong(
            Id: "1",
            Platform: "plug",
            Title: "夜航西飞",
            Artist: "陈粒",
            Album: "洄游",
            DurationMs: 240_000));
        host.LyricsText = "[00:01.00]夜航西飞\n[00:05.00]词";
        var adapter = new PluginLyricsSourceAdapter(host);

        IReadOnlyList<LyricsSearchCandidate> candidates = await adapter.SearchLyricsAsync(
            new LyricsSearchTarget("夜航西飞", "陈粒", "洄游", 240_000));

        LyricsSearchCandidate candidate = Assert.Single(candidates);
        Assert.Equal("plug", candidate.SourceId);
        Assert.Equal("插件源", candidate.SourceName);
        Assert.Equal("夜航西飞", candidate.TrackTitle);
        Assert.Equal("陈粒", candidate.Artist);
        Assert.Equal(240_000, candidate.DurationMs);
        Assert.True(candidate.HasSyncedLyrics);
        Assert.Contains("词", candidate.LyricsText);
        Assert.True(candidate.Score > 0);
    }

    [Fact]
    public async Task SourceAdapterFallsBackToDirectTitleWhenSearchEmpty()
    {
        var host = new FakePluginHost
        {
            Manifest = Manifest(id: "plug", name: "插件源", capabilities: new[] { "search", "lyrics" }),
        };
        host.LyricsText = "[00:01.00]晴天";
        var adapter = new PluginLyricsSourceAdapter(host);

        IReadOnlyList<LyricsSearchCandidate> candidates = await adapter.SearchLyricsAsync(
            new LyricsSearchTarget("晴天", "周杰伦"));

        LyricsSearchCandidate candidate = Assert.Single(candidates);
        Assert.Equal("晴天", candidate.TrackTitle);
        // 首轮「歌名 + 歌手」0 命中，退回纯歌名再搜一次；两次都空才用标题直调取词。
        Assert.Equal(2, host.SearchCalls);
        Assert.Equal(1, host.LyricsCalls);
    }

    [Fact]
    public async Task SourceAdapterReturnsEmptyWhenDisabledOrNoLyricsCapability()
    {
        var disabled = new FakePluginHost { IsInitialized = false };
        var disabledAdapter = new PluginLyricsSourceAdapter(disabled);
        Assert.False(disabledAdapter.IsEnabled);
        Assert.Empty(await disabledAdapter.SearchLyricsAsync(new LyricsSearchTarget("歌")));

        var noLyrics = new FakePluginHost
        {
            Manifest = Manifest(capabilities: new[] { "search" }),
        };
        var noLyricsAdapter = new PluginLyricsSourceAdapter(noLyrics);
        Assert.Empty(await noLyricsAdapter.SearchLyricsAsync(new LyricsSearchTarget("歌")));
        Assert.Equal(0, noLyrics.LyricsCalls);
    }
}
