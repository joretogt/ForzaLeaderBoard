# Builds installer\Output\ForzaLeaderBoard-Setup-<version>.exe
#   powershell -File installer\build.ps1
# Needs Inno Setup 6: winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup' }

$csproj = "$root\src\ForzaLeaderBoard.App\ForzaLeaderBoard.App.csproj"
$version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

dotnet publish $csproj -c Release -o "$root\publish" -nologo
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

& $iscc "/DAppVersion=$version" "$PSScriptRoot\ForzaLeaderBoard.iss"
if ($LASTEXITCODE) { throw 'Inno Setup compile failed' }
