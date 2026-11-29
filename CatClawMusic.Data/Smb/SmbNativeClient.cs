using System.ComponentModel;
using System.Runtime.InteropServices;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;
using CatClawMusic.Data.Remote;

namespace CatClawMusic.Data.Smb;

/// <summary>
/// Windows 原生 SMB：用 mpr.dll 的 WNetAddConnection2 建立会话，之后直接用 UNC
/// 枚举和读取。相比 SMBJ，这不需要额外的 jcifs 依赖，MediaFoundation 也能读取 UNC。
/// 认证状态挂在当前 Windows 登录会话上；测试/导入时建立，播放时直接复用。
/// </summary>
public sealed class SmbNativeClient : IDisposable
{
    private const int ResourceTypeDisk = 1;
    private static readonly object MapGate = new();
    private static readonly HashSet<string> Mapped = new(StringComparer.OrdinalIgnoreCase);

    public async Task<RemoteTestResult> TestAsync(ConnectionProfile profile, CancellationToken ct)
    {
        try
        {
            await Task.Run(() => Connect(profile), ct).ConfigureAwait(false);
            string root = SmbPath.UncRoot(profile);
            string basePath = SmbPath.UncPath(profile);
            if (!Directory.Exists(basePath)) return new RemoteTestResult(false, "共享目录不存在");
            await Task.Run(() =>
            {
                using var enumerator = Directory.EnumerateFileSystemEntries(basePath).GetEnumerator();
                if (enumerator.MoveNext()) { /* 目录可读即可 */ }
            }, ct).ConfigureAwait(false);
            return new RemoteTestResult(true, $"{root} 已连接");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or ArgumentException)
        {
            return new RemoteTestResult(false, ex.Message);
        }
    }

    public async Task<IReadOnlyList<RemoteFile>> ListAllAsync(
        ConnectionProfile profile,
        IProgress<RemoteImportProgress>? progress,
        CancellationToken ct)
    {
        await Task.Run(() => Connect(profile), ct).ConfigureAwait(false);
        string root = SmbPath.UncRoot(profile);
        string start = SmbPath.UncPath(profile);
        if (!Directory.Exists(start)) throw new IOException($"SMB 目录不存在：{start}");

        return await Task.Run(() =>
        {
            var files = new List<RemoteFile>();
            var pending = new Stack<string>();
            pending.Push(start);
            int dirs = 0;
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = pending.Pop();
                dirs++;
                if (dirs % 20 == 0)
                    progress?.Report(new RemoteImportProgress(0, 0, $"已扫描 {dirs} 个目录 / {files.Count} 个文件"));
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        var info = new FileInfo(file);
                        string relative = Path.GetRelativePath(root, file);
                        files.Add(new RemoteFile(
                            Path.GetFileName(file),
                            SmbPath.RemoteId(profile, relative),
                            false,
                            info.Length));
                    }
                    foreach (string child in Directory.EnumerateDirectories(dir))
                        pending.Push(child);
                }
                catch (UnauthorizedAccessException)
                {
                    // 某个子目录没权限就跳过，不阻断整次导入。
                }
                catch (IOException)
                {
                    // 单个目录读取失败继续；共享根不可读时会在入口处失败。
                }
            }
            return (IReadOnlyList<RemoteFile>)files;
        }, ct).ConfigureAwait(false);
    }

    public static string StreamUrl(ConnectionProfile profile, string remoteId)
    {
        (string share, _) = SmbPath.Split(profile);
        string value = remoteId.Replace('\\', '/').Trim('/');
        string relative = value.StartsWith(share + "/", StringComparison.OrdinalIgnoreCase)
            ? value[(share.Length + 1)..]
            : value;
        return SmbPath.UncPath(profile, relative);
    }

    private static void Connect(ConnectionProfile profile)
    {
        string host = SmbPath.NormalizeHost(profile.Host);
        (string share, _) = SmbPath.Split(profile);
        if (host.Length == 0) throw new ArgumentException("SMB 服务器地址不能为空");
        if (share.Length == 0) throw new ArgumentException("SMB 路径必须包含共享名，例如 /music/专辑");
        string root = SmbPath.UncRoot(profile);

        lock (MapGate)
        {
            if (Mapped.Contains(root)) return;
            try
            {
                AddConnection(root, profile);
                Mapped.Add(root);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1219)
            {
                // 同服务器已有不同凭据的连接：断开旧连接后重试一次。
                WNetCancelConnection2(root, 0, true);
                AddConnection(root, profile);
                Mapped.Add(root);
            }
        }
    }

    private static void AddConnection(string root, ConnectionProfile profile)
    {
        var resource = new NetResource
        {
            Type = ResourceTypeDisk,
            RemoteName = root,
        };
        int result = WNetAddConnection2(
            ref resource,
            string.IsNullOrEmpty(profile.Password) ? null : profile.Password,
            string.IsNullOrEmpty(profile.UserName) ? null : profile.UserName,
            0);
        if (result != 0)
        {
            string message = result switch
            {
                5 => "SMB 拒绝访问：用户名或密码错误",
                53 => "找不到 SMB 服务器",
                67 => "找不到 SMB 共享名",
                86 => "SMB 密码错误",
                1219 => "该 SMB 服务器已存在其他凭据的连接",
                1326 => "SMB 登录失败：用户名或密码错误",
                _ => "SMB 连接失败",
            };
            throw new Win32Exception(result, $"{message}（Win32 {result}）");
        }
    }

    public void Dispose()
    {
        // 连接属于当前登录会话，进程退出后由 Windows 清理；这里不主动断开会误伤正在播放的文件。
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(
        ref NetResource netResource,
        string? password,
        string? userName,
        int flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string name, int flags, bool force);
}
