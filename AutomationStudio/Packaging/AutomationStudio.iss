#ifndef MyAppVersion
  #define MyAppVersion "1.8.9"
#endif
#ifndef SourceDir
  #define SourceDir "artifacts\stage"
#endif
#ifndef ProjectRoot
  #define ProjectRoot ".."
#endif
#ifndef InstallerOutputDir
  #define InstallerOutputDir "artifacts\release"
#endif
#ifndef InstallerBaseName
  #define InstallerBaseName "NodeMeow-Setup"
#endif

#ifdef VerificationBuild
  #define EffectiveAppId "{{3E89D36C-4A7E-4D88-B9E8-63AC75536A27}"
  #define EffectiveAppName "节点喵 Release Verification"
#else
  #define EffectiveAppId "{{DA1B9FE1-FE96-460D-8C7E-E5F4E71338AD}"
  #define EffectiveAppName "节点喵"
#endif

[Setup]
AppId={#EffectiveAppId}
AppName={#EffectiveAppName}
AppVersion={#MyAppVersion}
AppVerName={#EffectiveAppName} {#MyAppVersion}
AppPublisher=SUBTILZIER
DefaultDirName={localappdata}\Programs\NodeMeow
DefaultGroupName=节点喵
UsePreviousGroup=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#InstallerOutputDir}
OutputBaseFilename={#InstallerBaseName}
SetupIconFile={#ProjectRoot}\Resources\NodeMeow.ico
UninstallDisplayIcon={app}\NodeMeow.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
SetupLogging=yes
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany=SUBTILZIER
VersionInfoDescription=节点喵安装程序
VersionInfoProductName=节点喵
VersionInfoProductVersion={#MyAppVersion}
MinVersion=10.0.17763
UsedUserAreasWarning=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "InnoLanguages\ChineseSimplified.isl"

#ifndef VerificationBuild
[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加快捷方式"; Flags: unchecked
#endif

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

#ifndef VerificationBuild
[Icons]
Name: "{group}\节点喵"; Filename: "{app}\NodeMeow.exe"
Name: "{group}\节点喵 运行器"; Filename: "{app}\NodeMeow.exe"; Parameters: "--runner"
Name: "{autodesktop}\节点喵"; Filename: "{app}\NodeMeow.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NodeMeow.exe"; Description: "启动节点喵"; Flags: nowait postinstall skipifsilent
#endif

[Code]
const
  ApplicationMutex = 'Local\SUBTILZIER.AutomationStudioWpf.SingleInstance';

function IsApplicationRunning(): Boolean;
begin
  Result := CheckForMutexes(ApplicationMutex);
end;

function RequestApplicationShutdown(): Boolean;
var
  ResultCode: Integer;
  ExecutablePath: String;
begin
  Result := False;
  ExecutablePath := ExpandConstant('{app}\NodeMeow.exe');
  { Upgrades may still be running the pre-rename build. }
  if not FileExists(ExecutablePath) then
    ExecutablePath := ExpandConstant('{app}\AutomationStudioWpf.exe');
  if not FileExists(ExecutablePath) then
    Exit;

  Result := Exec(
    ExecutablePath,
    '--shutdown-for-update',
    ExpandConstant('{app}'),
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode) and (ResultCode = 0);
end;

function WaitForApplicationExit(): Boolean;
var
  Counter: Integer;
begin
  for Counter := 1 to 120 do
  begin
    if not IsApplicationRunning() then
    begin
      Result := True;
      Exit;
    end;
    Sleep(500);
  end;
  Result := not IsApplicationRunning();
end;

function EnsureApplicationStopped(): String;
begin
  Result := '';
  if not IsApplicationRunning() then
    Exit;

  if not RequestApplicationShutdown() then
  begin
    Result := '节点喵 正在运行，且无法发送安全退出请求。请先在程序中退出，再重试。';
    Exit;
  end;

  if not WaitForApplicationExit() then
    Result := '节点喵 未在 60 秒内退出。可能取消了未保存资产确认；安装已中止，未覆盖任何程序文件。';
end;

#ifndef VerificationBuild
procedure RemoveLegacyLink(const LinkPath, OldExe: String);
var
  Shell, Link: Variant;
  Target: String;
begin
  if not FileExists(LinkPath) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(LinkPath);
    Target := Link.TargetPath;
    if CompareText(Target, OldExe) = 0 then
      DeleteFile(LinkPath);
  except
    Log('Skipped legacy shortcut: ' + LinkPath);
  end;
end;
#endif

procedure CurStepChanged(CurStep: TSetupStep);
var
  LegacyBase: String;
begin
  if CurStep <> ssPostInstall then Exit;
  LegacyBase := ExpandConstant('{app}\AutomationStudioWpf');
  if not FileExists(ExpandConstant('{app}\NodeMeow.exe')) or
     not FileExists(LegacyBase + '.exe') then Exit;
#ifndef VerificationBuild
  RemoveLegacyLink(ExpandConstant('{userprograms}\AutomationStudio\AutomationStudio.lnk'), LegacyBase + '.exe');
  RemoveLegacyLink(ExpandConstant('{userprograms}\AutomationStudio\AutomationStudio 运行器.lnk'), LegacyBase + '.exe');
  RemoveLegacyLink(ExpandConstant('{userdesktop}\AutomationStudio.lnk'), LegacyBase + '.exe');
  RemoveDir(ExpandConstant('{userprograms}\AutomationStudio'));
#endif
  DeleteFile(LegacyBase + '.exe');
  DeleteFile(LegacyBase + '.dll');
  DeleteFile(LegacyBase + '.deps.json');
  DeleteFile(LegacyBase + '.runtimeconfig.json');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := EnsureApplicationStopped();
end;

function InitializeUninstall(): Boolean;
var
  ErrorMessage: String;
begin
  ErrorMessage := EnsureApplicationStopped();
  Result := ErrorMessage = '';
  if not Result then
    MsgBox(ErrorMessage, mbError, MB_OK);
end;
