; JieTu 的安装程序（Inno Setup 7）。
;   ISCC /DAppVersion=1.0.0 /DArch=x64 /DSourceDir=<发布目录> /O<输出目录> installer\JieTu.iss
; 本文件必须存为带 BOM 的 UTF-8，确保 ISCC 正确读取中文文案。
; 命令行参数（静默安装 / 自检用）：/DESKTOPICON=0 不建桌面快捷方式，/AUTOSTART=0 不写开机启动；卸载时 /REMOVEDATA=1 连数据一起挪进回收站。

#ifndef AppVersion
  #error 要传 /DAppVersion=x.y.z
#endif
#ifndef Arch
  #error 要传 /DArch=x64 或 /DArch=arm64
#endif
#ifndef SourceDir
  #error 要传 /DSourceDir=<发布目录>
#endif

#ifndef TestKey
  ; AppId 永久固定：「设置 › 应用」里的登记与覆盖更新都靠它。
  #define AppIdValue "{{4B7E2A91-3D5C-4F18-A962-8E1C5B3D7049}"
  #define UninstallKeyName "{4B7E2A91-3D5C-4F18-A962-8E1C5B3D7049}_is1"
  #define RunValue "JieTu"
  #define ShortcutName "JieTu"
  #define MutexName "Local\JieTu"
  #define OutputSuffix ""
#else
  #define AppIdValue "JieTu.Test." + TestKey
  #define UninstallKeyName "JieTu.Test." + TestKey + "_is1"
  #define RunValue "JieTu.Probe." + TestKey
  #define ShortcutName "JieTu.Test." + TestKey
  #define MutexName "Local\JieTu.Probe." + TestKey
  #define OutputSuffix "-test-" + TestKey
#endif

[Setup]
AppId={#AppIdValue}
AppName=JieTu
AppVersion={#AppVersion}
AppVerName=JieTu {#AppVersion}
AppPublisher=JieTu
AppPublisherURL=https://github.com/hikling/JieTu
AppSupportURL=https://github.com/hikling/JieTu/issues
DefaultDirName={autopf}\JieTu
AppendDefaultDirName=yes
UsePreviousAppDir=yes
PrivilegesRequired=lowest
DisableWelcomePage=yes
DisableDirPage=auto
DisableProgramGroupPage=yes
DisableReadyPage=yes
ShowLanguageDialog=no
; 不让「重新启动管理器」强关，避免丢失尚未落盘的剪贴板记录；运行中时由 PrepareToInstall 调 --quit 优雅退出。
CloseApplications=no
RestartApplications=no
WizardStyle=modern dynamic windows11
WizardImageFile=wizard-large-*.png
WizardSmallImageFile=wizard-small-*.png
SetupIconFile=..\KittyTools\Resources\AppIcon.ico
UninstallDisplayIcon={app}\JieTu.exe
UninstallDisplayName=JieTu
OutputBaseFilename=JieTu-{#AppVersion}-windows-{#Arch}-setup{#OutputSuffix}
Compression=lzma2/max
SolidCompression=yes
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.19041

[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[InstallDelete]
; 升级时只清除旧版随包安装的五个专用图标。有道词典继续使用 youdao.png。
Type: files; Name: "{app}\Resources\ServiceLogo\baidu.png"
Type: files; Name: "{app}\Resources\ServiceLogo\deepl.png"
Type: files; Name: "{app}\Resources\ServiceLogo\google.png"
Type: files; Name: "{app}\Resources\ServiceLogo\tencent.png"
Type: files; Name: "{app}\Resources\ServiceLogo\volcengine.png"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#ShortcutName}"; Filename: "{app}\JieTu.exe"; Comment: "JieTu"
Name: "{userdesktop}\{#ShortcutName}"; Filename: "{app}\JieTu.exe"; Comment: "JieTu"; Check: ShouldCreateDesktopIcon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#RunValue}"; \
  ValueData: """{app}\JieTu.exe"""; Flags: uninsdeletevalue; Check: ShouldWriteAutostart

[Run]
Filename: "{app}\JieTu.exe"; Description: "现在打开 JieTu"; Flags: postinstall nowait skipifsilent
Filename: "{app}\JieTu.exe"; Flags: nowait; Check: ShouldAutoLaunchSilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  DesktopBox: TNewCheckBox;
  AutostartBox: TNewCheckBox;
  InstalledVersion: String;

{ ---------- 版本 ---------- }

function VersionPart(var S: String): Integer;
var
  P: Integer;
begin
  P := Pos('.', S);
  if P = 0 then
  begin
    Result := StrToIntDef(S, 0);
    S := '';
  end
  else
  begin
    Result := StrToIntDef(Copy(S, 1, P - 1), 0);
    Delete(S, 1, P);
  end;
end;

function CompareVersions(A, B: String): Integer;
var
  I, X, Y: Integer;
begin
  Result := 0;
  for I := 1 to 4 do
  begin
    X := VersionPart(A);
    Y := VersionPart(B);
    if X <> Y then
    begin
      if X > Y then
        Result := 1
      else
        Result := -1;
      exit;
    end;
  end;
end;

function IsUpdate: Boolean;
begin
  Result := InstalledVersion <> '';
end;

{ ---------- 运行中时优雅退出 ---------- }

function AppRunning: Boolean;
begin
  Result := CheckForMutexes('{#MutexName}');
end;

function AskAppToQuit(const Exe: String): Boolean;
var
  Code, I: Integer;
begin
  Result := not AppRunning;
  if Result then
    exit;
  if FileExists(Exe) then
    Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 50 do
  begin
    if not AppRunning then
    begin
      Result := True;
      exit;
    end;
    Sleep(200);
  end;
end;

{ ---------- 安装位置检查 ---------- }

function WithJieTuFolder(const Dir: String): String;
begin
  Result := RemoveBackslashUnlessRoot(Trim(Dir));
  if CompareText(ExtractFileName(Result), 'JieTu') <> 0 then
    Result := AddBackslash(Result) + 'JieTu';
end;

function IsSameOrUnder(const Dir, Parent: String): Boolean;
var
  Root: String;
begin
  Result := False;
  if Parent = '' then
    exit;
  Root := RemoveBackslashUnlessRoot(Parent);
  Result := (CompareText(Dir, Root) = 0) or (Pos(Lowercase(AddBackslash(Root)), Lowercase(Dir)) = 1);
end;

function CanWrite(const Dir: String): Boolean;
var
  Existed: Boolean;
  Probe: String;
begin
  Existed := DirExists(Dir);
  Result := ForceDirectories(Dir);
  if not Result then
    exit;
  Probe := AddBackslash(Dir) + '.jietu-write-test';
  Result := SaveStringToFile(Probe, 'x', False);
  DeleteFile(Probe);
  if not Existed then
    RemoveDir(Dir);
end;

function WhyNotInstallDir(const Dir: String): String;
begin
  Result := '';
  if (Length(Dir) < 4) or (Copy(Dir, 2, 2) <> ':\') then
    Result := '请选这台电脑磁盘上的文件夹。'
  else if IsSameOrUnder(Dir, ExpandConstant('{win}')) or IsSameOrUnder(Dir, ExpandConstant('{commonpf32}')) or
    IsSameOrUnder(Dir, ExpandConstant('{commonpf64}')) or IsSameOrUnder(Dir, ExpandConstant('{%ProgramFiles(Arm)|}')) then
    Result := '不能装在 Windows 或 Program Files 里（以后更新要管理员权限）。换一个位置，比如默认的那个。'
  else if Length(Dir) > 200 then
    Result := '这个位置的路径太长，请选一个浅一点的文件夹。'
  else if not CanWrite(Dir) then
    Result := '这个文件夹写不进去，换一个位置。';
end;

{ ---------- 安装 ---------- }

function InitializeSetup: Boolean;
begin
  Result := True;
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#UninstallKeyName}',
    'DisplayVersion', InstalledVersion) then
    InstalledVersion := '';
  if IsUpdate and (CompareVersions(InstalledVersion, '{#AppVersion}') >= 0) and (not WizardSilent) then
    Result := MsgBox('已经装了 JieTu ' + InstalledVersion + '，要重新安装吗？',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

procedure InitializeWizard;
begin
  DesktopBox := TNewCheckBox.Create(WizardForm);
  DesktopBox.Parent := WizardForm.SelectDirPage;
  DesktopBox.Left := WizardForm.DirEdit.Left;
  DesktopBox.Top := WizardForm.DirEdit.Top + WizardForm.DirEdit.Height + ScaleY(20);
  DesktopBox.Width := WizardForm.SelectDirPage.ClientWidth - DesktopBox.Left;
  DesktopBox.Height := ScaleY(20);
  DesktopBox.Caption := '在桌面上建快捷方式';
  DesktopBox.Checked := ExpandConstant('{param:desktopicon|1}') <> '0';

  AutostartBox := TNewCheckBox.Create(WizardForm);
  AutostartBox.Parent := WizardForm.SelectDirPage;
  AutostartBox.Left := WizardForm.DirEdit.Left;
  AutostartBox.Top := DesktopBox.Top + DesktopBox.Height + ScaleY(8);
  AutostartBox.Width := WizardForm.SelectDirPage.ClientWidth - AutostartBox.Left;
  AutostartBox.Height := ScaleY(20);
  AutostartBox.Caption := '开机时自动打开';
  AutostartBox.Checked := ExpandConstant('{param:autostart|1}') <> '0';
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectDir then
    WizardForm.NextButton.Caption := '安装'
  else if (CurPageID = wpReady) and IsUpdate then
    WizardForm.NextButton.Caption := '更新到 {#AppVersion}';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir, Why: String;
begin
  Result := True;
  if CurPageID <> wpSelectDir then
    exit;
  Dir := WithJieTuFolder(WizardDirValue);
  WizardForm.DirEdit.Text := Dir;
  Why := WhyNotInstallDir(Dir);
  if Why <> '' then
  begin
    SuppressibleMsgBox(Why, mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function ShouldWriteAutostart: Boolean;
begin
  Result := (not IsUpdate) and AutostartBox.Checked;
end;

function ShouldCreateDesktopIcon: Boolean;
begin
  Result := (not IsUpdate) and DesktopBox.Checked;
end;

function ShouldAutoLaunchSilent: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:launch|0}') = '1');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := WhyNotInstallDir(WithJieTuFolder(WizardDirValue));
  if Result <> '' then
    exit;
  if not AskAppToQuit(ExpandConstant('{app}\JieTu.exe')) then
    Result := 'JieTu 还开着。请从托盘菜单退出它，再运行一次安装程序。';
end;

{ ---------- 卸载 ---------- }

function InitializeUninstall: Boolean;
begin
  Result := AskAppToQuit(ExpandConstant('{app}\JieTu.exe'));
  if (not Result) and (not UninstallSilent) then
    MsgBox('JieTu 还开着。请从托盘菜单退出它，再卸载。', mbError, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RemoveData: Boolean;
  Params: String;
  Code: Integer;
begin
  if CurUninstallStep <> usUninstall then
    exit;
  RemoveData := ExpandConstant('{param:removedata|0}') = '1';
  if (not RemoveData) and (not UninstallSilent) then
    RemoveData := MsgBox('要同时删除你的数据吗？' + #13#10 + #13#10 +
      '剪贴板历史、设置、截图历史会挪进回收站。选「否」就留着，以后重装还能接着用。',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  Params := '--uninstall-cleanup';
  if RemoveData then
    Params := Params + ' --remove-data';
  Exec(ExpandConstant('{app}\JieTu.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code);
  Log('uninstall-cleanup exit=' + IntToStr(Code));
end;