using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Remote;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record RemoteConnectionRow(
    int Id,
    string Name,
    string ProtocolText,
    string Endpoint,
    bool IsEnabled,
    string StatusText);

/// <summary>页面表单的快照；View 只负责把控件里的字符串搬进这里。</summary>
public sealed record RemoteFormDraft(
    string Name,
    ProtocolType Protocol,
    string Host,
    string PortText,
    string BasePath,
    string UserName,
    string Password,
    bool UseHttps,
    int EditingId = 0);

public sealed record RemoteFormSnapshot(
    int EditingId,
    string Name,
    ProtocolType Protocol,
    string Host,
    string PortText,
    string BasePath,
    string UserName,
    string Password,
    bool UseHttps,
    string FormTitle);

public sealed record RemoteUiState
{
    public bool Busy { get; init; }
    public bool Importing { get; init; }
    public double Progress { get; init; }
    public string Message { get; init; } = "";
    public string? Error { get; init; }
    public IReadOnlyList<RemoteConnectionRow> Connections { get; init; } = Array.Empty<RemoteConnectionRow>();
    public int EditingId { get; init; }

    public bool HasConnections => Connections.Count > 0;

    public static RemoteUiState Empty => new();
}

/// <summary>
/// 远程音源页 VM。配置持久化和 HTTP 都在 Data，这里只做表单校验、
/// 连接编排和导入进度投影。
/// </summary>
public sealed partial class RemoteViewModel : ObservableObject
{
    private readonly IConnectionRepository _connections;
    private readonly IRemoteSourceService _remote;
    private readonly IUiDispatcher _ui;
    private readonly INavigationService _navigation;
    private IReadOnlyList<ConnectionProfile> _profiles = Array.Empty<ConnectionProfile>();

    private RemoteUiState _state = RemoteUiState.Empty;

    public RemoteUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
        }
    }

    public RemoteViewModel(
        IConnectionRepository connections,
        IRemoteSourceService remote,
        IUiDispatcher ui,
        INavigationService navigation)
    {
        _connections = connections;
        _remote = remote;
        _ui = ui;
        _navigation = navigation;
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    public async Task LoadAsync()
    {
        try
        {
            _profiles = await _connections.GetAllAsync().ConfigureAwait(true);
            Update(s => s with
            {
                Connections = _profiles.Select(Row).ToList(),
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    public RemoteFormSnapshot NewForm() => new(
        EditingId: 0,
        Name: "",
        Protocol: ProtocolType.Navidrome,
        Host: "",
        PortText: "4535",
        BasePath: "/",
        UserName: "",
        Password: "",
        UseHttps: false,
        FormTitle: "新建远程连接");

    public RemoteFormSnapshot FormFor(int id)
    {
        var p = _profiles.FirstOrDefault(x => x.Id == id);
        if (p is null) return NewForm();
        return new RemoteFormSnapshot(
            EditingId: p.Id,
            Name: p.Name,
            Protocol: p.Protocol,
            Host: p.Host,
            PortText: (p.Port > 0 ? p.Port : RemoteSourceRules.DefaultPort(p.Protocol, p.UseHttps)).ToString(),
            BasePath: p.BasePath,
            UserName: p.UserName,
            Password: p.Password,
            UseHttps: p.UseHttps,
            FormTitle: $"编辑 · {p.Name}");
    }

    public int DefaultPort(ProtocolType protocol, bool useHttps) =>
        RemoteSourceRules.DefaultPort(protocol, useHttps);

    /// <summary>保存后不自动导入；用户可以从列表里点“导入”，避免建连接就长时间卡住。</summary>
    public async Task SaveAsync(RemoteFormDraft draft)
    {
        if (State.Busy) return;
        string? validation = Validate(draft);
        if (validation is not null)
        {
            Update(s => s with { Error = validation });
            return;
        }

        Update(s => s with { Busy = true, Error = null, Message = "正在保存…" });
        try
        {
            int port = ParsePort(draft);
            var profile = new ConnectionProfile
            {
                Id = draft.EditingId,
                Name = draft.Name.Trim(),
                Protocol = draft.Protocol,
                Host = draft.Host.Trim(),
                Port = port,
                UserName = draft.UserName.Trim(),
                Password = draft.Password,
                BasePath = draft.BasePath.Trim(),
                IsEnabled = true,
                ApiVersion = "1.16.1",
                ClientName = "CatClawMusic",
                UseHttps = draft.UseHttps,
                ServerType = 0,
            };
            int id = await _connections.SaveAsync(profile).ConfigureAwait(true);
            _profiles = await _connections.GetAllAsync().ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                EditingId = id,
                Connections = _profiles.Select(Row).ToList(),
                Message = "已保存，可以测试连接或导入曲库",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "保存失败" });
        }
    }

    public async Task TestAsync(RemoteFormDraft draft)
    {
        if (State.Busy) return;
        string? validation = Validate(draft);
        if (validation is not null)
        {
            Update(s => s with { Error = validation });
            return;
        }

        Update(s => s with { Busy = true, Error = null, Message = "正在测试连接…" });
        try
        {
            var profile = DraftProfile(draft);
            var result = await _remote.TestAsync(profile).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Message = result.Ok ? $"连接成功：{result.Message}" : $"连接失败：{result.Message}",
                Error = result.Ok ? null : result.Message,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "测试失败" });
        }
    }

    public async Task TestConnectionAsync(int id)
    {
        if (State.Busy) return;
        var profile = _profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) return;
        Update(s => s with { Busy = true, Error = null, Message = $"正在测试 {profile.Name}…" });
        try
        {
            var result = await _remote.TestAsync(profile).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Message = result.Ok ? $"连接成功：{result.Message}" : $"连接失败：{result.Message}",
                Error = result.Ok ? null : result.Message,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "测试失败" });
        }
    }

    public async Task ImportAsync(int id)
    {
        if (State.Busy) return;
        var profile = _profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) return;
        Update(s => s with
        {
            Busy = true,
            Importing = true,
            Progress = 0,
            Error = null,
            Message = $"正在导入 {profile.Name}…",
        });
        try
        {
            var progress = new Progress<RemoteImportProgress>(p => _ui.Post(() =>
                Update(s => s with
                {
                    Progress = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0,
                    Message = p.Total > 0 ? $"{p.Detail}  {p.Done}/{p.Total}" : p.Detail,
                })));
            var result = await _remote.ImportAsync(profile, progress).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Importing = false,
                Progress = 1,
                Message = $"{profile.Name} 导入完成：新增 {result.Inserted} 首，更新 {result.Updated} 首",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with
            {
                Busy = false,
                Importing = false,
                Error = ex.Message,
                Message = "导入失败",
            });
        }
    }

    public async Task BackfillAsync(int id)
    {
        if (State.Busy) return;
        var profile = _profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null) return;
        Update(s => s with
        {
            Busy = true,
            Importing = true,
            Progress = 0,
            Error = null,
            Message = $"正在补全 {profile.Name} 的元数据…",
        });
        try
        {
            var progress = new Progress<RemoteImportProgress>(p => _ui.Post(() =>
                Update(s => s with
                {
                    Progress = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0,
                    Message = p.Total > 0 ? $"{p.Detail}  {p.Done}/{p.Total}" : p.Detail,
                })));
            var result = await _remote.BackfillMetadataAsync(profile, progress).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Importing = false,
                Progress = 1,
                Message = result.Total == 0
                    ? "没有缺少时长/歌手的曲目"
                    : $"补全完成：更新 {result.Updated} 首，跳过 {result.Skipped} 首，失败 {result.Failed} 首",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with
            {
                Busy = false,
                Importing = false,
                Error = ex.Message,
                Message = "补全失败",
            });
        }
    }

    public async Task DeleteAsync(int id)
    {
        if (State.Busy) return;
        try
        {
            await _connections.DeleteAsync(id).ConfigureAwait(true);
            _profiles = await _connections.GetAllAsync().ConfigureAwait(true);
            Update(s => s with
            {
                Connections = _profiles.Select(Row).ToList(),
                EditingId = s.EditingId == id ? 0 : s.EditingId,
                Message = "连接已删除；已导入的歌曲不会自动移除",
                Error = null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message, Message = "删除失败" });
        }
    }

    public async Task ToggleAsync(int id)
    {
        var profile = _profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null || State.Busy) return;
        try
        {
            await _connections.SetEnabledAsync(id, !profile.IsEnabled).ConfigureAwait(true);
            _profiles = await _connections.GetAllAsync().ConfigureAwait(true);
            Update(s => s with
            {
                Connections = _profiles.Select(Row).ToList(),
                Message = profile.IsEnabled ? "连接已停用" : "连接已启用",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Error = ex.Message });
        }
    }

    private static string? Validate(RemoteFormDraft draft)
    {
        if (draft.Name.Trim().Length == 0) return "连接名称不能为空";
        if (draft.Host.Trim().Length == 0) return "服务器地址不能为空";
        int port = ParsePort(draft);
        if (port is < 1 or > 65535) return "端口必须在 1-65535 之间";
        if (draft.Protocol == ProtocolType.Navidrome && draft.UserName.Trim().Length == 0)
            return "Navidrome 需要用户名";
        if (draft.Protocol == ProtocolType.SMB)
        {
            var (share, _) = SmbPath.Split(new ConnectionProfile
            {
                Host = draft.Host.Trim(),
                BasePath = draft.BasePath.Trim(),
                ShareName = null,
            });
            if (share.Length == 0) return "SMB 路径需要包含共享名，例如 /music/专辑";
        }
        return null;
    }

    private static int ParsePort(RemoteFormDraft draft)
    {
        if (!int.TryParse(draft.PortText.Trim(), out int port)) return 0;
        return port;
    }

    private ConnectionProfile DraftProfile(RemoteFormDraft draft) => new()
    {
        Id = draft.EditingId,
        Name = draft.Name.Trim(),
        Protocol = draft.Protocol,
        Host = draft.Host.Trim(),
        Port = ParsePort(draft),
        UserName = draft.UserName.Trim(),
        Password = draft.Password,
        BasePath = draft.BasePath.Trim(),
        IsEnabled = true,
        ApiVersion = "1.16.1",
        ClientName = "CatClawMusic",
        UseHttps = draft.UseHttps,
    };

    private static RemoteConnectionRow Row(ConnectionProfile p) => new(
        p.Id,
        p.Name,
        p.Protocol switch
        {
            ProtocolType.Navidrome => "Navidrome",
            ProtocolType.SMB => "SMB",
            ProtocolType.Emby => "Emby",
            ProtocolType.Jellyfin => "Jellyfin",
            ProtocolType.Plex => "Plex",
            ProtocolType.Dlna => "DLNA",
            ProtocolType.Nfs => "NFS",
            ProtocolType.Ftp => "FTP",
            ProtocolType.Sftp => "SFTP",
            _ => "WebDAV",
        },
        p.Protocol == ProtocolType.SMB
            ? SmbPath.Display(p)
            : p.Origin + (string.IsNullOrWhiteSpace(p.BasePath) ? "" : p.BasePath.StartsWith('/') ? p.BasePath : "/" + p.BasePath),
        p.IsEnabled,
        p.IsEnabled ? "已启用" : "已停用");

    private void Update(Func<RemoteUiState, RemoteUiState> mutate) => State = mutate(State);
}
