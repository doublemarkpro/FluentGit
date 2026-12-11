param([string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts'), [string] $Iscc)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (!$Iscc) {
    $compiler = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    $Iscc = if ($compiler) { $compiler.Source } else { Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe' }
}
if (!(Test-Path -LiteralPath $Iscc)) { throw 'Install Inno Setup 6.7 or pass -Iscc with the path to ISCC.exe.' }
$Iscc = (Resolve-Path -LiteralPath $Iscc).Path
$work = [IO.Directory]::CreateTempSubdirectory('FluentGit-installer-').FullName
Push-Location $root
try {
    [xml] $project = Get-Content 'src/FluentGit/FluentGit.csproj' -Raw
    $version = [string]$project.Project.PropertyGroup.Version
    if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)(?:-preview\.([1-9]\d?))?$') { throw "Unsupported installer version: $version" }
    $revision = if ($Matches[4]) { [int]$Matches[4] } else { 100 }
    $fileVersion = '{0}.{1}.{2}.{3}' -f $Matches[1], $Matches[2], $Matches[3], $revision
    $legacyVersion = '{0}.{1}.{2}' -f $Matches[1], $Matches[2], ([int]$Matches[3] * 100 + $revision)
    $publish = Join-Path $work 'publish'
    dotnet publish src/FluentGit/FluentGit.csproj -c Release -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o $publish
    if ($LASTEXITCODE) { throw 'WinUI publish failed.' }

    & $Iscc "/DVersionLabel=$version" "/DBuildVersion=$fileVersion" "/DLegacyVersion=$legacyVersion" "/DPublishDir=$publish" "/O$work" packaging/FluentGit.iss
    if ($LASTEXITCODE) { throw 'Inno Setup build failed.' }
    $name = "FluentGit-$version-win-x64-setup.exe"
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $destination = Join-Path $output $name
    Copy-Item -LiteralPath (Join-Path $work $name) -Destination $destination
    $sha = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$destination.sha256", "$sha  $name" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Write-Output $destination
} finally {
    Pop-Location
    $scratch = [IO.Path]::GetFullPath($work)
    if ((Split-Path -Parent $scratch) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Split-Path -Leaf $scratch) -like 'FluentGit-installer-*') {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
