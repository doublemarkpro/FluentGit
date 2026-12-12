[Setup]
AppId=FluentGit
AppName=FluentGit
AppVersion={#VersionLabel}
AppPublisher=FluentGit
AppPublisherURL=https://github.com/doublemarkpro/FluentGit
DefaultDirName={code:DefaultInstallDir}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousTasks=yes
ShowLanguageDialog=no
WizardStyle=modern
SetupIconFile={#PublishDir}\Assets\FluentGit.ico
UninstallDisplayIcon={app}\FluentGit.exe
VersionInfoVersion={#BuildVersion}
VersionInfoProductTextVersion={#VersionLabel}
OutputBaseFilename=FluentGit-{#VersionLabel}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
SetupLogging=yes
RestartApplications=no
SetupMutex=FluentGit.PerUser.Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

[CustomMessages]
en.Newer=A newer version of FluentGit is already installed.
zh.Newer=此计算机已经安装了更高版本的 FluentGit。
en.LegacyError=Windows Installer could not migrate the previous installation (error %1).%nLog: %2
zh.LegacyError=Windows Installer 无法迁移旧版（错误 %1）。%n日志位于 %2
en.MissingSource=The original MSI for the installed version is unavailable. Restore its installer in %1 and retry.
en.Restart=Windows must restart before the old installation can be replaced. Restart Windows and run Setup again.
en.CloseApp=Close FluentGit, then retry the upgrade.
zh.MissingSource=找不到已安装版本的原始 MSI。请将该版本的 MSI 放回 %1，然后重试。
zh.Restart=Windows 需要重启才能替换旧版。请重启 Windows 后重新运行安装程序。
zh.CloseApp=请关闭正在运行的 FluentGit，再重试升级。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.mui,*.pdb"; Flags: ignoreversion recursesubdirs
Source: "{#PublishDir}\en-us\*.mui"; DestDir: "{app}\en-us"; Flags: ignoreversion
Source: "{#PublishDir}\zh-CN\*.mui"; DestDir: "{app}\zh-CN"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\FluentGit"; Filename: "{app}\FluentGit.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\FluentGit"; Filename: "{app}\FluentGit.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[InstallDelete]
Type: files; Name: "{userdesktop}\FluentGit.lnk"; Tasks: not desktopicon; Check: WasInstalled

[Registry]
Root: HKCU; Subkey: "Software\FluentGit\Installer"; ValueType: string; ValueName: "InstalledBuild"; ValueData: "{#BuildVersion}"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Run]
Filename: "{app}\FluentGit.exe"; Description: "{cm:LaunchProgram,FluentGit}"; Flags: postinstall nowait skipifsilent

[Code]
const
  InstallerKey = 'Software\FluentGit\Installer';
  UpgradeCode = '{AE29F703-BF77-46D4-B350-FE24A0A500CE}';
  LegacyFamilyKey = 'Software\Microsoft\Installer\UpgradeCodes\307F92EA77FB4D643B05EF420A5A00EC';
  NoMoreItems = 259;
var
  LegacyProduct, LegacyDir, LegacyLog: String;
  LegacySource, BackupDir, BackupMsi: String;
  LegacyDesktop, LegacyRemoved: Boolean;
  ExistingInstall, DesktopChoiceInitialized: Boolean;

function MsiEnumRelatedProducts(Family: String; Reserved, Index: Cardinal; Product: String): Cardinal;
  external 'MsiEnumRelatedProductsW@msi.dll stdcall delayload';
function MsiGetProductInfo(Product, Prop, Value: String; var Length: Cardinal): Cardinal;
  external 'MsiGetProductInfoW@msi.dll stdcall delayload';
function MsiQueryFeatureState(Product, Feature: String): Integer;
  external 'MsiQueryFeatureStateW@msi.dll stdcall delayload';

function ProductInfo(Prop: String): String;
var
  Count: Cardinal;
begin
  Count := 0;
  MsiGetProductInfo(LegacyProduct, Prop, '', Count);
  Count := Count + 1;
  SetLength(Result, Count);
  if MsiGetProductInfo(LegacyProduct, Prop, Result, Count) = 0 then
    SetLength(Result, Count)
  else Result := '';
end;
function NewerThan(Installed, Candidate: String): Boolean;
var
  OldVersion, NewVersion: Int64;
begin
  Result := StrToVersion(Installed, OldVersion) and StrToVersion(Candidate, NewVersion)
    and (ComparePackedVersion(OldVersion, NewVersion) > 0);
end;

function InitializeSetup(): Boolean;
var
  Installed, Product: String;
  Status, Desktop: Cardinal;
begin
  Result := False;
  ExistingInstall := RegQueryStringValue(HKCU, InstallerKey, 'InstalledBuild', Installed);
  if ExistingInstall and NewerThan(Installed, '{#BuildVersion}') then begin
    SuppressibleMsgBox(CustomMessage('Newer'), mbError, MB_OK, IDOK);
    Exit;
  end;
  { Clean installs do not open an MSI session, even when the service is unavailable. }
  if RegKeyExists(HKCU, LegacyFamilyKey) then begin
    SetLength(Product, 39);
    Status := MsiEnumRelatedProducts(UpgradeCode, 0, 0, Product);
    if Status = 0 then begin
      LegacyProduct := Copy(Product, 1, 38);
      RegQueryStringValue(HKCU, InstallerKey, 'InstallFolder', LegacyDir);
      Installed := ProductInfo('VersionString');
      LegacyDesktop := (MsiQueryFeatureState(LegacyProduct, 'DesktopShortcut') = 3) or
        (RegQueryDWordValue(HKCU, InstallerKey, 'DesktopShortcut', Desktop) and (Desktop = 1));
      LegacySource := AddBackslash(ProductInfo('InstallSource')) + ExtractFileName(ProductInfo('PackageName'));
      if not FileExists(LegacySource) then
        LegacySource := ExpandConstant('{localappdata}\FluentGit\InstallerCache\FluentGit-') + Installed + '-x64.msi';
      if NewerThan(Installed, '{#LegacyVersion}') then begin
        SuppressibleMsgBox(CustomMessage('Newer'), mbError, MB_OK, IDOK);
        Exit;
      end;
    end;
    if (Status <> 0) and (Status <> NoMoreItems) then begin
      SuppressibleMsgBox(SysErrorMessage(Status), mbError, MB_OK, IDOK);
      Exit;
    end;
  end;
  Result := True;
end;

function WasInstalled(): Boolean;
begin
  Result := ExistingInstall or (LegacyProduct <> '');
end;

function DefaultInstallDir(Param: String): String;
begin
  Result := LegacyDir;
  if Result = '' then Result := ExpandConstant('{localappdata}\Programs\FluentGit');
end;

procedure CurPageChanged(PageID: Integer);
var
  I: Integer;
begin
  if (PageID <> wpSelectTasks) or DesktopChoiceInitialized or (LegacyProduct = '') or ExistingInstall then Exit;
  DesktopChoiceInitialized := True;
  for I := 1 to ParamCount do
    if (Pos('/TASKS=', Uppercase(ParamStr(I))) = 1) or
       (Pos('/MERGETASKS=', Uppercase(ParamStr(I))) = 1) then Exit;
  if LegacyDesktop then
    WizardSelectTasks('desktopicon');
end;

function RunMsi(Arguments, LogFile: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\msiexec.exe'),
      Arguments + ' /qn /norestart /L*v "' + LogFile + '"', '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Log('Could not start Windows Installer: ' + SysErrorMessage(Result));
end;

procedure DiscardBackup();
begin
  if BackupMsi <> '' then begin
    DeleteFile(BackupMsi);
    RemoveDir(BackupDir);
    RemoveDir(ExtractFileDir(BackupDir));
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Status: Integer;
  Stream: TFileStream;
  OldExe: String;
begin
  if (LegacyProduct = '') or LegacyRemoved then Exit;
  Log('Migrating ' + LegacyProduct + ' from ' + LegacyDir + ' with tasks: ' + WizardSelectedTasks(False));
  OldExe := AddBackslash(LegacyDir) + 'FluentGit.exe';
  if (LegacyDir <> '') and FileExists(OldExe) then begin
    try
      Stream := TFileStream.Create(OldExe, fmOpenReadWrite or fmShareDenyNone);
      Stream.Free;
    except
      Result := CustomMessage('CloseApp');
      Exit;
    end;
  end;

  { A legacy uninstall also deletes its original installer cache. Keep the full
    package outside that cache until the replacement has been installed. }
  BackupDir := ExpandConstant('{localappdata}\FluentGit\InstallerRecovery\') + LegacyProduct;
  BackupMsi := AddBackslash(BackupDir) + ExtractFileName(LegacySource);
  if not FileExists(LegacySource) or not ForceDirectories(BackupDir) or
     not CopyFile(LegacySource, BackupMsi, False) then begin
    Result := FmtMessage(CustomMessage('MissingSource'), [LegacySource]);
    Exit;
  end;
  LegacyLog := ExpandConstant('{log}') + '.migration.log';
  Status := RunMsi('/x ' + LegacyProduct, LegacyLog);
  LegacyRemoved := (Status = 0) or (Status = 3010);
  if not LegacyRemoved then begin
    Result := FmtMessage(CustomMessage('LegacyError'), [IntToStr(Status), LegacyLog]);
    DiscardBackup();
  end;
  if Status = 3010 then begin
    NeedsRestart := True;
    Result := CustomMessage('Restart');
  end;
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if (Step = ssPostInstall) and LegacyRemoved then begin
    LegacyRemoved := False;
    DiscardBackup();
  end;
end;

procedure DeinitializeSetup();
var
  PackagePath, Arguments, Folder: String;
  Status: Integer;
begin
  if not LegacyRemoved then Exit;
  { Inno has rolled back its own files. Let MSI restore the old files and
    product registration together, including the source used by future repairs. }
  PackagePath := BackupMsi;
  if FileExists(LegacySource) or (ForceDirectories(ExtractFileDir(LegacySource)) and CopyFile(BackupMsi, LegacySource, True)) then
    PackagePath := LegacySource;
  Arguments := '/i "' + PackagePath + '" ADDLOCAL=FluentGit';
  if LegacyDesktop then Arguments := Arguments + ',DesktopShortcut';
  if LegacyDir <> '' then begin
    Folder := RemoveBackslashUnlessRoot(LegacyDir);
    if Copy(Folder, Length(Folder), 1) = '\' then Folder := Folder + '\';
    Arguments := Arguments + ' INSTALLFOLDER="' + Folder + '"';
  end;
  Status := RunMsi(Arguments, LegacyLog + '.restore.log');
  if ((Status = 0) or (Status = 3010)) and (PackagePath <> BackupMsi) then DiscardBackup()
  else if (Status <> 0) and (Status <> 3010) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('LegacyError'), [IntToStr(Status), LegacyLog + '.restore.log']) + #13#10 + BackupMsi, mbError, MB_OK, IDOK);
end;
