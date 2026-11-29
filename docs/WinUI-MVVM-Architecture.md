# CatClawMusic Windows · MVVM 架构规范

> 适用工程：`CatClawMusic.Core` / `CatClawMusic.Data` / `CatClawMusic.WinUI` / `CatClawMusic.Tests`
> 目标：把 Android（Kotlin/Compose）的业务规则原样搬到 Windows 原生栈，同时让 View 从第一行起就无法绕过 ViewModel 直接摸数据或播放器。

## 1. 依赖方向

```
Views ──► ViewModels ──► Core.Models / Core.Abstractions
                             ▲
                    Data ────┘（实现 Core 接口）
```

| 工程 | 目标框架 | 可以引用 | 绝对不能引用 |
| --- | --- | --- | --- |
| `CatClawMusic.Core` | `net11.0` | 纯 BCL | Data、WinUI、Microsoft.UI、Win2D、NAudio、SQLite |
| `CatClawMusic.Data` | `net11.0-windows` | Core、SQLite、NAudio、TagLibSharp | WinUI、Microsoft.UI、Win2D |
| `CatClawMusic.WinUI` | `net11.0-windows` | Core、Data（仅组合根）、WinUI/Win2D、CommunityToolkit.Mvvm | 在 View/VM 里直接 new 数据或播放器实现 |
| `CatClawMusic.Tests` | `net11.0-windows` | Core、Data、xUnit | — |

**唯一允许 Data 出现在 UI 工程的位置是 `CompositionRoot.cs`。** 页面和 ViewModel 只认 `Core.Abstractions` 里的接口。

## 2. 页面与 ViewModel 契约

- 每个页面一个 VM：`LibraryPage` → `LibraryViewModel`（去掉 `Page` 后缀），也接受 `LibraryPageViewModel`；`ShellWindow` → `ShellViewModel`。
- 页面必须有无参构造（XAML 加载器要求），在构造里通过 `App.GetService<OwnViewModel>()` 取**自己的** VM。这是 View 解析服务的唯一豁免；`ShellWindow` 额外允许取 `INavigationService` 用于导航。
- code-behind 只做三件事：`InitializeComponent()`、把控件事件转成 VM 意图方法、`OnNavigatedTo` 传参。禁止查库、联网、读文件、碰播放器。
- VM 构造参数只能是接口（`ILibraryRepository`、`IPlaybackService`、`IUiDispatcher`…），不能出现 `LibraryRepository`、`WasapiPlaybackService`、`SqliteConnection` 等实现类型。
- VM 不引用 `Microsoft.UI.*`、`Microsoft.Graphics.*`、`Windows.UI.*`、`System.IO`、`System.Net.Http`、NAudio、SQLite；所有 I/O 通过 Core 接口下沉到 Data。
- VM 不阻塞：禁止 `.Result`、`.Wait()`；异步方法一路 `await`。

## 3. UiState 与命令

- 每个 VM 暴露一个**只读** `State`（`public XxxUiState State { get; private set; }`），整对象替换并 `OnPropertyChanged()`；不使用 `[ObservableProperty]` 生成可写属性。
- `XxxUiState` 是 `sealed record`，属性全部 `init`，列表每次换新实例；XAML 统一 `{x:Bind ViewModel.State.Prop, Mode=OneWay}`。
- UI 记录（`SongRow`、`AlbumRow`、`QueueRow`、`LyricRow`…）只承载纯数据，不出现 `ImageSource`、`Brush` 等 WinUI 类型。
- 用户动作走 `[RelayCommand]` 或 `public` 意图方法（`ShowTab`、`SetQuery`、`PlaySong`、`SeekTo`…），View 不修改 State。
- 一次性事件（导航、提示）用 `INavigationService` / `event` 抽象，不塞进 UiState 字符串。

> M2 说明：少量提示文案（“正在扫描”“暂无歌词”）仍是 VM 输出的纯字符串，尚未资源化；结构性约束（依赖方向、只读 State、无阻塞、无实现类型）已全部由闸门强制。M2 新增的 EQ、统计、备份同样只经过 Core 接口。
>
> M3 说明：远程音源的 HTTP/XML/JSON、SMB 原生会话与 UNC 处理全部在 `Data/Remote`、`Data/Smb`；`RemoteViewModel` 只依赖 `IConnectionRepository`、`IRemoteSourceService`、`IRemoteTrackCache`、`IRemoteCacheService`。远程播放由 `WasapiPlaybackService` 在 Data 内部先缓存/复制再解码；远程封面/歌词由导入服务在 Data 内部落成本地文件。网易云的 weapi 加密、Cookie 持久化与网页接口在 `Data/Netease`，`NeteaseViewModel` 只认 `INeteaseService`。View/VM 仍然看不到 `HttpClient`、mpr.dll、URL 凭据或缓存细节。

## 4. 组合根与 DI

`CompositionRoot.Build()` 是唯一装配点：

```csharp
services.AddSingleton<IAppPaths>(new AppPaths());
services.AddSingleton<ILibraryRepository, LibraryRepository>();
services.AddSingleton<IConnectionRepository, ConnectionRepository>();
services.AddSingleton<IRemoteSourceService, RemoteSourceService>();
services.AddSingleton<IRemoteTrackCache, RemoteTrackCache>();
services.AddSingleton<IRemoteArtworkCache, RemoteArtworkCache>();
services.AddSingleton<IRemoteLyricsCache, RemoteLyricsCache>();
services.AddSingleton<IRemoteCacheService, RemoteCacheService>();
services.AddSingleton<INeteaseService>(sp => new NeteaseService(sp.GetRequiredService<IAppPaths>()));
services.AddSingleton<IPlaybackService, WasapiPlaybackService>();
services.AddSingleton<LibraryViewModel>();
services.AddSingleton<RemoteViewModel>();
services.AddSingleton<NeteaseViewModel>();
```

- 仓储、扫描、歌词、设置、播放、导航、文件选择器全部注册为接口 → 实现。
- 页面 VM 注册为单例，构造注入。
- `App` 在 `OnLaunched` 之前构建容器；`App.GetService<T>()` 只给页面取自己的 VM。
- 不用 EF Core / Prism / 其他 MVVM 框架；只用 `CommunityToolkit.Mvvm` + `Microsoft.Extensions.DependencyInjection`。

## 5. 三道闸门

### 第一道：构建前脚本

`CatClawMusic.WinUI.csproj` 的 `MvvmGate` target 在 `BeforeBuild` 调用：

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File tools/mvvm-check.ps1
```

规则与测试完全一致：

| 编号 | 范围 | 命中即失败 |
| --- | --- | --- |
| MVVM001 | `WinUI/Views/**`（`.cs`/`.xaml`） | `CatClawMusic.Data`、`Microsoft.Data.Sqlite`、`NAudio`、`HttpClient`、`new *ViewModel(`、`DataContext=new` |
| MVVM002 | 页面 code-behind | `GetService<T>()` 取了非本页 VM（`ShellWindow` 的 `INavigationService` 除外） |
| MVVM003 | `WinUI/ViewModels/**` | `Microsoft.UI`、`Microsoft.Graphics`、`Windows.UI`、`CatClawMusic.Data`、NAudio、SQLite、`System.IO`、`System.Net.Http`、`.Result`、`.Wait(`、`[ObservableProperty]` |
| MVVM004 | `Core/**` | `CatClawMusic.Data`、`CatClawMusic.WinUI`、`Microsoft.UI` |
| MVVM005 | `Data/**` | `Microsoft.UI`、`Microsoft.Graphics`、`CatClawMusic.WinUI` |
| MVVM006 | `Views/*.xaml` | 缺对应 VM，或 VM 未在 `CompositionRoot` 注册 |

应急跳过（只用于确认“不是闸门误报”，不要提交带违规的代码）：

```powershell
dotnet build CatClawMusic.Windows.slnx -p:SkipMvvmGate=true
```

### 第二道：架构测试

`CatClawMusic.Tests/Architecture/MvvmArchitectureTests.cs` 直接扫源码文本（不加载 WinUI 程序集），与脚本同规则，另加：

- 反向检查：每个 `*ViewModel.cs` 必须有对应页面，避免孤儿 VM。
- `ViewModelsAreRegisteredWithOnlyAbstractions`：每个 VM 已在组合根注册；构造参数以 `I` 开头且该接口也在组合根注册。

### 第三道：运行验证

- `dotnet test` 全绿（Core 规则、Data schema/仓储/扫描、架构）。
- 启动应用，走一遍「设置选目录 → 扫描 → 列表 → 点播 → 正在播放/队列同步」；这是 DI 与绑定在真实 UI 线程上的最终验证。

## 6. 新增页面清单

1. 在 `Views/` 加 `XxxPage.xaml` + `.xaml.cs`，无参构造，只取 `XxxViewModel`。
2. 在 `ViewModels/` 加 `XxxViewModel`，构造只注入接口；`State` 只读，`XxxUiState` 用 `record`。
3. 在 `CompositionRoot` 注册 `AddSingleton<XxxViewModel>()`。
4. `dotnet build`（会自动跑第一道闸门）→ `dotnet test`。
5. 如果要新依赖，先加 Core 接口，再在 Data 实现，最后在组合根装配；不要把实现类型带进 VM。

## 7. 相关文档

- 移植进度：[`WinUI-Port-Matrix.md`](WinUI-Port-Matrix.md)
- M2 验收：[`WinUI-M2-Verification.md`](WinUI-M2-Verification.md)
- Android 原规范：[`Android-MVVM-Architecture.md`](Android-MVVM-Architecture.md)
- 视觉稿：[`winui3-landscape-redesign.html`](winui3-landscape-redesign.html)
