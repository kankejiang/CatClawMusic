; CatClawMusic Windows 安装包（Inno Setup 6）
; 先运行 tools/publish-winui.ps1 生成 ..\artifacts\win-x64，再用 ISCC 编译本文件。

[Setup]
AppId={{8D4C1E2A-6B2F-4D7A-9E31-4D8F3A6B7C10}
AppName=CatClaw Music
AppVersion=1.0.0
AppPublisher=CatClaw
DefaultDirName={autopf}\CatClawMusic
DefaultGroupName=CatClaw Music
UninstallDisplayIcon={app}\CatClawMusic.WinUI.exe
OutputDir=Output
OutputBaseFilename=CatClawMusic-Setup-x64
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
WizardStyle=modern

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Files]
Source: "..\artifacts\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\CatClaw Music"; Filename: "{app}\CatClawMusic.WinUI.exe"
Name: "{autodesktop}\CatClaw Music"; Filename: "{app}\CatClawMusic.WinUI.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标："; Flags: unchecked

[Run]
Filename: "{app}\CatClawMusic.WinUI.exe"; Description: "启动 CatClaw Music"; Flags: nowait postinstall skipifsilent
