param([string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts'), [string] $MakeNsis)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
$work = [IO.Directory]::CreateTempSubdirectory('FluentGit-installer-').FullName

Push-Location $root
try {
    [xml] $project = Get-Content 'src/FluentGit/FluentGit.csproj' -Raw
    $version = [string]$project.Project.PropertyGroup.Version
    if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)(?:-preview\.([1-9]\d?))?$') { throw "Unsupported installer version: $version" }
    # MSI compares only three numeric fields. Reserve the final slot of each patch for the stable build.
    $revision = if ($Matches[4]) { [int]$Matches[4] } else { 100 }
    $msiVersion = '{0}.{1}.{2}' -f $Matches[1], $Matches[2], ([int]$Matches[3] * 100 + $revision)
    $fileVersion = '{0}.{1}.{2}.{3}' -f $Matches[1], $Matches[2], $Matches[3], $revision
    if (!$MakeNsis) {
        $compiler = Get-Command makensis.exe -ErrorAction SilentlyContinue
        $MakeNsis = if ($compiler) { $compiler.Source } else { Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe' }
    }
    if (!(Test-Path -LiteralPath $MakeNsis)) { throw 'Install NSIS 3 or pass -MakeNsis with the path to makensis.exe.' }
    $publish = Join-Path $work 'publish'
    $name = "FluentGit-$version-win-x64-setup.exe"
    dotnet tool restore
    if ($LASTEXITCODE) { throw 'WiX tool restore failed.' }
    dotnet tool run wix -- extension add WixToolset.UI.wixext/5.0.2
    if ($LASTEXITCODE) { throw 'WiX dialog library restore failed.' }
    dotnet publish src/FluentGit/FluentGit.csproj -c Release -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o $publish
    if ($LASTEXITCODE) { throw 'WinUI publish failed.' }
    $payload = Join-Path $work 'FluentGit.msi'
    dotnet tool run wix -- build packaging/FluentGit.wxs packaging/InstallerUI.wxs -arch x64 -culture zh-CN -ext WixToolset.UI.wixext/5.0.2 -d "PublishDir=$publish" -d "InstallerVersion=$msiVersion" -d "DisplayVersion=$version" -intermediateFolder (Join-Path $work 'obj') -o $payload
    if ($LASTEXITCODE) { throw 'MSI build failed.' }
    $iconFile = Join-Path $publish 'Assets/FluentGit.ico'
    $package = Join-Path $work $name
    & $MakeNsis /INPUTCHARSET UTF8 "/DVERSION=$version" "/DFILEVERSION=$fileVersion" "/DMSIVERSION=$msiVersion" "/DMSI=$payload" "/DAPPICON=$iconFile" "/DOUTPUT=$package" packaging/Setup.nsi
    if ($LASTEXITCODE) { throw 'NSIS setup build failed.' }
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $destination = Join-Path $output $name
    Copy-Item -LiteralPath $package -Destination $destination
    $sha = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$destination.sha256", "$sha  $name" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Write-Output $destination
} finally {
    Pop-Location
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    $scratch = [IO.Path]::GetFullPath($work)
    if ((Split-Path -Parent $scratch) -eq $tempRoot -and (Split-Path -Leaf $scratch) -like 'FluentGit-installer-*') {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
