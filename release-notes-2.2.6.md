# CatClawMusic 2.2.6

CatClawMusic 2.2.6 将最低安装要求降到 Android 10：Android 12 及以上保持完整功能，Android 10 保证可安装并正常使用核心功能。版本号 `2.2.6`，`versionCode 226`。

## Android 10 兼容

- 最低系统版本从 Android 12（API 31）降到 Android 10（API 29）。
- 修复 Android 10 上调用“所有文件访问”接口导致的崩溃风险；权限页隐藏 Android 10 无法授予的「所有文件访问」项。
- Android 10 仍可从系统 MediaStore 扫描本地歌曲并打开本地曲库；未提供的码率显示为未知、流派留空。
- 选择公共存储文件夹时显示降级提示，可继续使用网络音乐、在线曲库及系统媒体库里的本地歌曲。
- Android 10 上下载音乐改存到应用专属外部目录，不再尝试写公共目录：
  `Android/data/com.catclaw.music.kt/files/Music/CatClawMusic`
- Android 10 暂不可用：自定义本地文件夹、基于真实路径的本地同步、公共目录下载、本地歌词/封面/标签直接写回、AI 写公共文件。
- 悬浮球接入 Android 10 支持的前台服务方式。

## Android 12 及以上

- 保持原来的完整功能与存储路径：
  - 「所有文件访问」授权与直接路径访问；
  - 公共下载目录 `/storage/emulated/0/CatClawMusic/Music`；
  - 自定义文件夹扫描、路径同步、本地标签/侧车写回；
  - MediaStore 完整字段与前台服务类型。

## 安装要求

- Android 10+（minSdk 29）
- arm64-v8a
- release 签名，覆盖安装保留原设置与数据（原 Android 12+ 用户可直接升级）
- 网络同步支持标准 WebDAV；SMB 与 Navidrome 回写暂不支持

## 交付

- 文件：`catclaw.music-2.2.6-arm64.apk`
- 版本：`2.2.6` / `versionCode 226`
- 大小：35,685,319 字节（约 34.0 MiB）
- SHA-256：`849AF7DE41F9E789C73DC5F0DDE47DD0B20E12B1A736FB865ABCA5D7130ACAA3`
- 测试：全量 JVM 单元测试通过；Android 10 模拟器启动/权限/扫描/降级提示验证通过；Android 14 模拟器启动冒烟通过

感谢使用猫爪音乐。
