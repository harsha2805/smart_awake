<#
.SYNOPSIS
  Builds a Smart Awake release: self-contained + Lite publishes, the installer,
  portable zips, SHA256SUMS.txt, and latest.json (the in-app update feed).

.DESCRIPTION
  The version comes from <Version> in SmartAwake\SmartAwake.csproj. Previous
  release files in installer_output are moved to installer_output\old_installations\<version>.
  Upload SmartAwake_Setup_<version>.exe and latest.json to
  https://holostack.in/smartawake/ — upload latest.json LAST, so the feed never
  points at an installer that isn't there yet.

  latest.json is signed with the offline release key (SmartAwake.FeedSigner; see
  docs/RELEASING.md). The script checks the key before building and fails without it,
  because apps from 3.0.0 on ignore unsigned or wrongly signed feeds.

  -SkipFeed leaves out latest.json and needs no signing key: the GitHub workflow
  builds that way, and publish-release.ps1 signs the feed afterwards.

.EXAMPLE
  .\build-release.ps1 -Notes "Searchable task picker, quick mouse mover, update check."
#>
param(
    [string]$Notes = "",
    [string]$BaseUrl = "https://holostack.in/smartawake",
    [switch]$SkipFeed
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$project = Get-Content "SmartAwake\SmartAwake.csproj"
$version = ($project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "No <Version> found in SmartAwake.csproj" }
Write-Host "Building Smart Awake $version" -ForegroundColor Cyan

# Only a copy running from this folder locks the build; an installed one doesn't.
$running = Get-Process SmartAwake -ErrorAction SilentlyContinue |
    Where-Object { -not $_.Path -or $_.Path.StartsWith("$PSScriptRoot\", [StringComparison]::OrdinalIgnoreCase) }
if ($running) { throw "Smart Awake is running (PID $($running.Id -join ', ')). Exit it from the tray first." }

# Fail fast (before the long publish) if the release signing key is missing or not trusted by this build.
if (-not $SkipFeed) { dotnet run --project SmartAwake.FeedSigner -- check }
if (-not $SkipFeed -and $LASTEXITCODE) { throw "Update signing key check failed (see docs/RELEASING.md)" }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
          "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
          "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found. Install: winget install -e --id JRSoftware.InnoSetup --scope user" }

$publish = "SmartAwake\bin\Release\net10.0-windows\win-x64\publish"
$publishLite = "SmartAwake\bin\Release\publish-lite"
foreach ($dir in $publish, $publishLite) { if (Test-Path $dir) { Remove-Item $dir -Recurse -Force } }

dotnet publish SmartAwake -c Release
if ($LASTEXITCODE) { throw "Self-contained publish failed" }
dotnet publish SmartAwake -c Release -p:SelfContained=false -p:PublishReadyToRun=false -o $publishLite
if ($LASTEXITCODE) { throw "Lite publish failed" }

$out = "installer_output"
New-Item -ItemType Directory -Force $out | Out-Null
. .\release-lib.ps1
Move-OldReleaseFiles $out $version

& $iscc /Q installer.iss
if ($LASTEXITCODE) { throw "Inno Setup failed" }

$setup = "SmartAwake_Setup_$version.exe"
$zip = "SmartAwake_${version}_Portable.zip"
$zipLite = "SmartAwake_${version}_Portable_Lite.zip"
Compress-Archive -Path "$publish\SmartAwake.exe", "$publish\*_cor3.dll", LICENSE, NOTICE -DestinationPath "$out\$zip" -CompressionLevel Optimal -Force
Compress-Archive -Path "$publishLite\SmartAwake.exe", LICENSE, NOTICE -DestinationPath "$out\$zipLite" -CompressionLevel Optimal -Force

$hashes = [ordered]@{}
foreach ($name in $setup, $zip, $zipLite) { $hashes[$name] = (Get-FileHash "$out\$name" -Algorithm SHA256).Hash }
($hashes.GetEnumerator() | ForEach-Object { "{0}  {1}" -f $_.Value, $_.Key }) -join "`n" |
    Set-Content "$out\SHA256SUMS.txt" -Encoding ascii -NoNewline

if ($SkipFeed) {
    Remove-Item "$out\latest.json" -ErrorAction SilentlyContinue
} else {
    Write-UpdateFeed $version $out $Notes $BaseUrl
}

Get-ChildItem $out -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize
if (-not $SkipFeed) { Write-Host "Upload $setup (and the zips), then latest.json, to $BaseUrl/" -ForegroundColor Green }
