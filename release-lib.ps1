<#
.SYNOPSIS
  Shared release steps, dot-sourced by build-release.ps1, publish-release.ps1 and
  the GitHub release workflow. ASCII only: Windows PowerShell 5.1 runs it too.
#>

$ReleaseRepo = "harsha2805/smart_awake"
$ReleaseSite = "https://holostack.in/smartawake"

# The "## [x.y.z]" section of CHANGELOG.md, without its heading.
function Get-ChangelogSection([string]$Version) {
    $changelog = Get-Content (Join-Path $PSScriptRoot CHANGELOG.md) -Raw -Encoding utf8
    $section = [regex]::Match($changelog, "(?ms)^## \[$([regex]::Escape($Version))\][^\r\n]*\r?\n(.*?)(?=^## \[|\z)")
    if (-not $section.Success) { throw "CHANGELOG.md has no '## [$Version]' section. Write up this release's changes first." }
    $section.Groups[1].Value.Trim()
}

# The notes shown in the update prompt: the section's bold lead-ins, as plain text.
function Get-UpdateNotes([string]$Version) {
    $notes = ([regex]::Matches((Get-ChangelogSection $Version), '(?m)^- \*\*(.+?)\*\*', 'Singleline, Multiline') |
        ForEach-Object { $_.Groups[1].Value -replace '\s+', ' ' }) -join ' '
    if (-not $notes) { throw "The CHANGELOG.md section for $Version has no '- **Lead-in.**' items to use as update notes." }
    $notes
}

# The GitHub release's description.
function Get-ReleaseBody([string]$Version) {
    @"
$(Get-ChangelogSection $Version)

---

**Install:** download ``SmartAwake_Setup_$Version.exe`` below and run it. It installs for your account, with no administrator prompt.
**Portable:** ``SmartAwake_${Version}_Portable.zip`` runs from any folder. The Lite zip is smaller but needs the .NET 10 Desktop Runtime.
**Verify:** the SHA-256 of each file is in ``SHA256SUMS.txt``.
**Not code-signed:** if Windows says "Windows protected your PC", choose More info, then Run anyway.
"@
}

# Moves files of other versions out of $Out into $Out\old_installations\<version>.
function Move-OldReleaseFiles([string]$Out, [string]$Version) {
    $previous = Get-ChildItem $Out -File | Where-Object { $_.Name -match '^SmartAwake_(Setup_)?(\d+\.\d+\.\d+)' -and $Matches[2] -ne $Version }
    foreach ($file in $previous) {
        $null = $file.Name -match '(\d+\.\d+\.\d+)'
        $archive = Join-Path $Out "old_installations\$($Matches[1])"
        New-Item -ItemType Directory -Force $archive | Out-Null
        Move-Item $file.FullName $archive -Force
        foreach ($meta in "SHA256SUMS.txt", "latest.json") {
            if (Test-Path "$Out\$meta") { Move-Item "$Out\$meta" (Join-Path $archive $meta) -Force }
        }
    }
}

# Writes latest.json for the installer in $Out and signs it with the offline release
# key. Released apps ignore an unsigned or wrongly signed feed.
function Write-UpdateFeed([string]$Version, [string]$Out, [string]$Notes, [string]$BaseUrl = $ReleaseSite) {
    $setup = "SmartAwake_Setup_$Version.exe"
    $feed = [ordered]@{
        version = $Version
        url     = "$BaseUrl/$setup"
        sha256  = (Get-FileHash "$Out\$setup" -Algorithm SHA256).Hash
        notes   = $Notes
        page    = $BaseUrl
    } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path (Resolve-Path $Out).Path latest.json), $feed)
    dotnet run --project (Join-Path $PSScriptRoot SmartAwake.FeedSigner) -- sign "$Out\latest.json" | Out-Host
    if ($LASTEXITCODE) { throw "Signing latest.json failed" }
}
