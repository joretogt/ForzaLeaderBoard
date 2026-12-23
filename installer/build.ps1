# Builds installer\Output\ForzaLeaderBoard-Setup-<version>.exe and the shareable
# bundle installer\Output\ForzaLeaderBoard-<version>.zip (setup + docs + SHA256).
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

# Shareable bundle: setup + the documents, plus a checksum to verify the download.
$out = "$PSScriptRoot\Output"
$setup = "$out\ForzaLeaderBoard-Setup-$version.exe"
$stage = "$out\ForzaLeaderBoard-$version"
Remove-Item $stage, "$stage.zip" -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $stage | Out-Null
Copy-Item $setup $stage
Copy-Item "$root\docs\HowTo.txt" "$stage\How to use Forza Leaderboard.txt"
Copy-Item "$root\docs\DISCLAIMER.txt", "$root\THIRD-PARTY-NOTICES.txt" $stage
Copy-Item "$root\LICENSE" "$stage\LICENSE.txt"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
Set-Content "$stage\SHA256.txt" "$hash  $(Split-Path $setup -Leaf)" -Encoding ascii
Compress-Archive "$stage\*" "$stage.zip"
Remove-Item $stage -Recurse -Force
Write-Host "Bundle: $stage.zip"
