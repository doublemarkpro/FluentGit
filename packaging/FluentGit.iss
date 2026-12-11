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
Compression=lzma2/fast
SolidCompression=yes
SetupLogging=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

[CustomMessages]
en.Newer=A newer version of FluentGit is already installed.
zh.Newer=此计算机已经安装了更高版本的 FluentGit。
en.LegacyError=Windows Installer could not migrate the previous installation (error %1).%nLog: %2
zh.LegacyError=Windows Installer 无法迁移旧版（错误 %1）。%n日志位于 %2
en.CloseApp=Close FluentGit, then retry the upgrade.
zh.CloseApp=请关闭正在运行的 FluentGit，再重试升级。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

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
  InstallStateAbsent = 2;
  Rollback = 0;
  Commit = 1;
var
  LegacyProduct, LegacyDir, LegacyLog: String;
  Transaction: Cardinal;
  OwnerEvent: THandle;
  ExistingInstall: Boolean;

function MsiEnumRelatedProducts(Family: String; Reserved, Index: Cardinal; Product: String): Cardinal;
  external 'MsiEnumRelatedProductsW@msi.dll stdcall delayload';
function MsiGetProductInfo(Product, Prop, Value: String; var Length: Cardinal): Cardinal;
  external 'MsiGetProductInfoW@msi.dll stdcall delayload';
function MsiBeginTransaction(Name: String; Flags: Cardinal; var Handle: Cardinal; var Event: THandle): Cardinal;
  external 'MsiBeginTransactionW@msi.dll stdcall delayload';
function MsiConfigureProduct(Product: String; Level, State: Integer; Arguments: String): Cardinal;
  external 'MsiConfigureProductExW@msi.dll stdcall delayload';
function MsiSetInternalUI(Level: Cardinal; Window: LongWord): Cardinal;
  external 'MsiSetInternalUI@msi.dll stdcall delayload';
function MsiEnableLog(Mode: Cardinal; Path: String; Attributes: Cardinal): Cardinal;
  external 'MsiEnableLogW@msi.dll stdcall delayload';
function MsiEndTransaction(State: Cardinal): Cardinal;
  external 'MsiEndTransaction@msi.dll stdcall delayload';
function MsiCloseHandle(Handle: Cardinal): Cardinal;
  external 'MsiCloseHandle@msi.dll stdcall delayload';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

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
  Count, Status: Cardinal;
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
      Count := 64;
      SetLength(Installed, Count);
      Status := MsiGetProductInfo(LegacyProduct, 'VersionString', Installed, Count);
      if (Status = 0) and NewerThan(Copy(Installed, 1, Count), '{#LegacyVersion}') then begin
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

procedure InitializeWizard();
var
  Desktop: Cardinal;
  I: Integer;
begin
  if (LegacyProduct = '') or ExistingInstall then Exit;
  for I := 1 to ParamCount do
    if (Pos('/TASKS=', Uppercase(ParamStr(I))) = 1) or
       (Pos('/MERGETASKS=', Uppercase(ParamStr(I))) = 1) then Exit;
  if RegQueryDWordValue(HKCU, InstallerKey, 'DesktopShortcut', Desktop) and (Desktop = 1) then
    WizardSelectTasks('desktopicon');
end;

procedure FinishMigration(State: Cardinal);
var
  Status: Cardinal;
begin
  if Transaction = 0 then Exit;
  Status := MsiEndTransaction(State);
  MsiCloseHandle(Transaction);
  CloseHandle(OwnerEvent);
  Transaction := 0;
  if Status <> 0 then RaiseException(FmtMessage(CustomMessage('LegacyError'), [IntToStr(Status), LegacyLog]));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Status: Cardinal;
  Stream: TFileStream;
  OldExe: String;
begin
  if (LegacyProduct = '') or (Transaction <> 0) then Exit;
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
  { Keep the MSI rollback script alive until Inno has installed the replacement. }
  LegacyLog := ExpandConstant('{log}') + '.migration.log';
  MsiEnableLog($1FFF, LegacyLog, 0);
  MsiSetInternalUI(2, 0);
  Status := MsiBeginTransaction('FluentGit upgrade', 0, Transaction, OwnerEvent);
  if Status = 0 then begin
    Status := MsiConfigureProduct(LegacyProduct, 0, InstallStateAbsent, 'REMOVE=ALL REBOOT=ReallySuppress');
    if Status <> 0 then FinishMigration(Rollback);
  end;
  if Status <> 0 then begin
    NeedsRestart := Status = 3010;
    Result := FmtMessage(CustomMessage('LegacyError'), [IntToStr(Status), LegacyLog]);
  end;
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssPostInstall then FinishMigration(Commit);
end;

procedure DeinitializeSetup();
begin
  FinishMigration(Rollback);
end;
