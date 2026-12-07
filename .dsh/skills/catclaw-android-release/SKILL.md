---
name: catclaw-android-release
description: 'Publish a new CatClawMusic Android release when the user says “发布新版本”: bump the last version segment, collect every change since the previous tag, update CHANGELOG and release notes, build/sign the arm64 APK, commit and push, tag, and upload the APK to GitHub Releases.'
whenToUse: 用户说“发布新版本”、要求发版、上传 APK 到 GitHub，或要求按本项目固定流程发布 CatClawMusic Android 新版本时。
---

# CatClawMusic Android 发布

本技能是发布流程的唯一入口。除非用户明确给出目标版本，否则 **版本号最后一位 +1**。

## 1. 版本号

在 `CatClawMusic.Android/app/build.gradle.kts` 读取：

```kotlin
versionCode = 221
versionName = "2.2.1"
```

用户只说“发布新版本”时：

- `2.2.1` → `2.2.2`（只加最后一段，保留 major/minor）。
- `versionCode` 同步 +1：`221` → `222`。
- 用户明确说“发布 2.3.0”时用用户的版本，不自动加一；`versionCode` 至少要比上一版大。
- 不得复用已发布过的版本号或 tag。

先检查：

```powershell
git describe --tags --abbrev=0
git tag --list "v<目标版本>"
gh release view "v<目标版本>" --json tagName
```

tag 或 GitHub Release 已存在就停止，不要覆盖。

## 2. 读取上一版之后的全部改动

以上一个 release tag 为基线，同时覆盖未提交工作区：

```powershell
$prev = git describe --tags --abbrev=0
git log --oneline "$prev..HEAD"
git status --short
git diff
```

- 读取每个提交的实际改动，不只看标题。
- 未跟踪的新文件/资源也要算。
- 排除构建产物、临时截图、密钥、日志和本机配置。

更新：

- `CHANGELOG.md`：在顶部新增 `## <版本>（YYYY-MM-DD）`，按用户能感知的功能/修复分组。
- `release-notes-<版本>.md`：面向下载者的发布说明，包含版本、改动、安装要求、APK 名称/大小/SHA-256（构建后填）。

不要只写 commit 标题；说明实际行为变化。

## 3. 版本号与发布说明

修改 `app/build.gradle.kts`：

```kotlin
versionCode = <上一版 + 1>
versionName = "<新版本>"
```

创建 `release-notes-<新版本>.md`。不要动签名配置和 `abiFilters`，发布包只保留 `arm64-v8a`。

## 4. 测试与构建

```powershell
cd C:\Code\CatClawMusic\CatClawMusic.Android
$env:JAVA_HOME='C:\Program Files\Android\openjdk\jdk-21.0.8'
$env:GRADLE_OPTS='-Djavax.net.ssl.trustStoreType=WINDOWS-ROOT'
.\gradlew.bat --console=plain test
```

测试必须全部通过。发布脚本会构建 arm64 签名 APK；签名材料：

- keystore：`C:\Code\CatClawMusic\catclaw.keystore`
- alias：`catclaw`
- 密码由项目 `release-android.ps1` 读取，不要把密码写进日志或发布说明。

## 5. 提交、打 tag、上传

发布脚本要求工作区除 `app/build.gradle.kts` 和新 release notes 外是干净的。先提交源代码、资源、CHANGELOG、设计稿等：

```powershell
cd C:\Code\CatClawMusic
git add <相关文件>
git commit -m "feat: <版本> <摘要>"
```

然后把 `versionCode/versionName` 和新 release notes 留作未提交改动，运行：

```powershell
$env:JAVA_HOME='C:\Program Files\Android\openjdk\jdk-21.0.8'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\release-android.ps1 -NoPause
```

脚本会：

1. 校验 keystore、gh 登录、tag/Release 未占用、工作区干净。
2. 构建 arm64 单 ABI signed release APK。
3. 校验包名、versionCode、versionName 和签名。
4. 提交版本号/release notes。
5. 打 annotated tag，推送 `origin`（没有 `gitee` remote 时自动跳过）。
6. `gh release create` 上传 `publish-apk/<版本>/catclaw.music-<版本>-arm64.apk`。

如果 APK 已由当前 HEAD 构建且没有代码变化，才可用 `-SkipBuild`；否则重新构建。

## 6. 验证并回报

```powershell
gh release view "v<版本>" --json tagName,name,url,assets,isDraft,isPrerelease
```

同时确认：

```powershell
& 'C:\Program Files (x86)\Android\android-sdk\build-tools\36.0.0\aapt.exe' dump badging `
  'C:\Code\CatClawMusic\publish-apk\<版本>\catclaw.music-<版本>-arm64.apk'
```

最终回报必须包含：

- GitHub Release URL
- APK asset URL
- versionName / versionCode
- APK 大小和 SHA-256
- 这次相对上一版的改动摘要
- 测试结果
- 工作区是否干净、commit/tag

## 约束

- 不要改版本号却不发布，也不要在发布时漏掉 `versionCode`。
- 不要在测试失败、签名失败、tag 冲突或 gh 未登录时继续。
- 不要覆盖已存在的 tag/Release。
- 不要强制推送，不要删除远程 tag。
- 发布完成后保持 `master` 与 `origin/master` 同步。
