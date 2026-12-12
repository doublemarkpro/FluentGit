# Runs only as the disposable standard account created by installer-acceptance.yml.
param([ValidateSet('Fresh','Migration','Native')][string] $Phase)
$ErrorActionPreference = 'Stop'
$stage = $PSScriptRoot
Start-Transcript "$stage\results\$Phase.txt" | Out-Null
# CreateProcessWithLogon loads HKCU but can inherit the runner's environment.
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$sid = $identity.User.Value
$env:USERPROFILE = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
$env:USERNAME = $identity.Name.Split('\')[-1]
$env:LOCALAPPDATA = "$env:USERPROFILE\AppData\Local"
$env:APPDATA = "$env:USERPROFILE\AppData\Roaming"
$env:TEMP = "$env:LOCALAPPDATA\Temp"
$env:TMP = $env:TEMP
[void][IO.Directory]::CreateDirectory($env:TEMP)
$profileData = $env:LOCALAPPDATA
$folder = Join-Path $profileData 'Programs\FluentGit acceptance'
$desktopDir = [IO.Directory]::CreateDirectory("$env:USERPROFILE\Desktop")
$desktop = Join-Path $desktopDir.FullName 'FluentGit.lnk'
$arp = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FluentGit_is1'
$family = 'HKCU:\Software\Microsoft\Installer\UpgradeCodes\307F92EA77FB4D643B05EF420A5A00EC'
$candidate = "$stage\candidate.exe"
$version = (Get-Item $candidate).VersionInfo.ProductVersion.Trim()
function Run([string]$Exe, [string]$Arguments) {
    $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -WindowStyle Hidden -PassThru -Wait
    return $p.ExitCode
}
function Check($Condition, $Message) {
    if (!$Condition) { throw $Message }
    Write-Output "PASS $Message"
}
function CheckInstalled {
    Check (Test-Path $arp) 'Native uninstall registration exists'
    $installedVersion = (Get-Item "$folder\FluentGit.exe").VersionInfo.ProductVersion
    Check ($installedVersion -like "$version+*") "Installed $installedVersion matches $version at $folder"
    Check (Test-Path "$folder\FluentGit.dll") 'Self-contained app files are present'
    Check (Test-Path $desktop) 'Desktop shortcut exists'
}
function RemoveInstalled {
    $uninstall = (Get-ItemProperty $arp).UninstallString.Trim('"')
    Check ((Run $uninstall '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART') -eq 0) 'Uninstaller completed'
    Check (!(Test-Path $arp) -and !(Test-Path "$folder\FluentGit.exe") -and !(Test-Path $desktop)) 'Registration, binaries and shortcut removed'
}
# The standard account may inherit a module search path without Get-FileHash.
# These are tiny, fixed JSON fixtures. Compare their exact bytes across upgrades.
function Get-FixtureBytes([string]$Path) {
    return [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path))
}
function CheckProfile {
    foreach ($item in $fixtures.GetEnumerator()) {
        Check ((Get-FixtureBytes $item.Key) -ceq $item.Value) "Preserved $($item.Key)"
    }
}
try {

    Check ([Security.Principal.WindowsIdentity]::GetCurrent().Name -like '*\FluentGitTest') 'Disposable standard user'
    $silent = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    $data = "$profileData\FluentGit"
    $fixtures = @{}
    $examples = @{
        'preferences.json' = '{"Language":"en-US","Workspaces":{"Acceptance":["C:\\sample"]}}'
        'repositories.json' = '["C:\\sample"]'
        'Easy\sample.json' = '{"Drafts":{"main":"simple draft"}}'
        'drafts\sample.json' = '{"Text":"professional draft","Amend":false,"BeforeAmend":""}'
    }
    foreach ($example in $examples.GetEnumerator()) {
        $file = Join-Path $data $example.Key
        [void][IO.Directory]::CreateDirectory((Split-Path $file))
        [IO.File]::WriteAllText($file, $example.Value)
        $fixtures[$file] = Get-FixtureBytes $file
    }
    if ($Phase -eq 'Fresh') {
        Check ((Run "$stage\legacy.exe" "/S /D=$folder") -eq 1625) 'System policy blocked the actual MSI installer'
        Check (!(Test-Path $family)) 'No legacy products registered'
        Check ((Run $candidate "$silent /DIR=`"$folder`" /TASKS=desktopicon /LOG=`"$stage\results\fresh.log`"") -eq 0) 'Direct per-user installation succeeded'
        CheckInstalled
        RemoveInstalled
    } elseif ($Phase -eq 'Native') {
        Check ((Run "$stage\legacy.exe" "$silent /DIR=`"$folder`" /TASKS=desktopicon /LOG=`"$stage\results\original.log`"") -eq 0) 'Previous Inno package installed'
        $old = (Get-Item "$folder\FluentGit.exe").VersionInfo.ProductVersion
        $blocked = "$profileData\Blocked destination"
        [void][IO.Directory]::CreateDirectory("$blocked\FluentGit.exe")
        Check ((Run $candidate "$silent /DIR=`"$blocked`" /LOG=`"$stage\results\rollback.log`"") -ne 0) 'Conflicting destination rejected'
        Check ((Test-Path $arp) -and (Test-Path $desktop) -and (Get-Item "$folder\FluentGit.exe").VersionInfo.ProductVersion -eq $old) 'Failed upgrade preserved previous version'
        CheckProfile
        Check ((Run $candidate "$silent /LOG=`"$stage\results\upgrade.log`"") -eq 0) 'Inno upgrade succeeded'
        CheckInstalled
        CheckProfile
        RemoveInstalled
    } else {
        [void][IO.Directory]::CreateDirectory($data)
        'preserve' | Set-Content "$data\acceptance.txt"
        $key = 'HKCU:\Software\FluentGit\Installer'
        New-Item $key -Force | Out-Null
        New-ItemProperty $key DesktopShortcut -PropertyType DWord -Value 1 -Force | Out-Null
        $legacyExit = Run "$stage\legacy.exe" "/S /D=$folder"
        if ($legacyExit) {
            Get-Content "$env:TEMP\FluentGit-1.4.0-setup.log" | Select-String 'error|return value 3|policy|inprogressinstallinfo' | Select-Object -Last 30
            throw "Original 1.4.0 returned $legacyExit"
        }
        Check (Test-Path "$folder\FluentGit.exe") 'Original 1.4.0 installed at custom path'
        Check ((Test-Path $family) -and (Test-Path $desktop)) 'Legacy MSI and desktop shortcut registered'
        $blocked = "$profileData\Blocked destination"
        [void][IO.Directory]::CreateDirectory("$blocked\FluentGit.exe")
        Check ((Run $candidate "$silent /DIR=`"$blocked`" /LOG=`"$stage\results\rollback.log`"") -ne 0) 'Conflicting destination rejected'
        Check ((Test-Path $family) -and (Get-Item "$folder\FluentGit.exe").VersionInfo.ProductVersion -like '1.4.0+*') 'Failed upgrade preserved old registration and executable'
        Check (Test-Path $desktop) 'Failed upgrade restored the desktop shortcut'
        CheckProfile
        Check ((Run $candidate "$silent /LOG=`"$stage\results\upgrade.log`"") -eq 0) 'Major upgrade succeeded'
        CheckInstalled
        CheckProfile
        Check (!(Test-Path $family)) 'Legacy MSI registration retired'
        Check ((Get-Content "$data\acceptance.txt") -eq 'preserve') 'Upgrade preserved user data'
        RemoveInstalled
        Check (Test-Path "$data\acceptance.txt") 'Uninstall preserved user data'
    }
    CheckProfile
    New-Item -Type File "$stage\results\$Phase.pass" | Out-Null
} catch { Write-Output $_; exit 1 }
finally { Stop-Transcript | Out-Null }
