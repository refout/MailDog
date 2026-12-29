; MailDog 安装包脚本（Inno Setup 6）
; 由 src/build/package.ps1 调用，版本 / 源目录 / 输出目录通过 /D 传入。
; 手工编译示例：
;   ISCC.exe /DMyAppVersion=0.1.0 /DMySourceDir=..\..\..\dist\win-x64\MailDog MailDog.iss

#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

#ifndef MySourceDir
  #define MySourceDir "..\..\..\dist\win-x64\MailDog"
#endif

#ifndef MyOutputDir
  #define MyOutputDir "..\..\..\dist"
#endif

#ifndef MyRuntime
  #define MyRuntime "win-x64"
#endif

[Setup]
AppId={{A3B7F1E0-5C4D-4F8A-9B62-2D7E1C9A4F10}
AppName=MailDog
AppVersion={#MyAppVersion}
AppVerName=MailDog {#MyAppVersion}
AppPublisher=refout
AppComments=MailDog mail client
DefaultDirName={autopf}\MailDog
DefaultGroupName=MailDog
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#MyOutputDir}
OutputBaseFilename=MailDog-{#MyAppVersion}-{#MyRuntime}-setup
SetupIconFile=..\..\MailDog.UI\Assets\maildog.ico
UninstallDisplayIcon={app}\MailDog.UI.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#MySourceDir}\MailDog.Engine.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MySourceDir}\MailDog.UI.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MySourceDir}\cli\MailDog-cli.zip"; DestDir: "{app}\cli"; Flags: ignoreversion
Source: "{#MySourceDir}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MySourceDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; 0.3.0 起 CLI 不再默认安装；升级时清掉旧版留在安装目录的顶层文件。
Type: files; Name: "{app}\MailDog.Cli.exe"
Type: files; Name: "{app}\maildog.cmd"

[Icons]
Name: "{group}\MailDog"; Filename: "{app}\MailDog.UI.exe"
Name: "{autodesktop}\MailDog"; Filename: "{app}\MailDog.UI.exe"; Tasks: desktopicon

[Run]
; 静默升级由应用传入 /LAUNCHAPP=1，装完直接拉起新版本；普通安装不自动启动。
Filename: "{app}\MailDog.UI.exe"; Description: "{cm:LaunchProgram,MailDog}"; Flags: nowait; Check: ShouldLaunchApp

[Registry]
; 协议与应用标识是运行时写进 HKCU 的，卸载时一并清掉，避免留下指向已删除程序的条目。
Root: HKCU; Subkey: "Software\Classes\maildog"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\MailDog.MailDog.App"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\MailDog.mailto"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\MailDog.Eml"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.eml\OpenWithProgids"; ValueType: string; ValueName: "MailDog.Eml"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Clients\Mail\MailDog"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\MailDog"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "MailDog"; ValueData: "Software\MailDog\Capabilities"; Flags: uninsdeletevalue

[UninstallDelete]
Type: files; Name: "{userappdata}\Microsoft\Windows\SendTo\MailDog.lnk"
Type: filesandordirs; Name: "{localappdata}\MailDog\JumpList"

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /IM MailDog.UI.exe /F"; Flags: runhidden; RunOnceId: "KillUI"
Filename: "{cmd}"; Parameters: "/C taskkill /IM MailDog.Engine.exe /F"; Flags: runhidden; RunOnceId: "KillEngine"

[Code]
function ShouldLaunchApp: Boolean;
begin
  Result := ExpandConstant('{param:LAUNCHAPP|0}') = '1';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // 0.3.22 及更早版本会把关闭窗口转成隐藏到托盘，Restart Manager 关不掉旧进程；
  // 安装文件前强制结束残留的界面和后台，避免文件占用导致升级中断。
  // 不要加 /T：静默升级时安装器本身是由 MailDog.UI 拉起的子进程，
  // /T 会把安装器一起结束，表现为安装界面刚出现就闪退。
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM MailDog.UI.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM MailDog.Engine.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
  Result := '';
end;
