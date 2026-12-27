<#
.SYNOPSIS
  Releases Smart Awake <version>: tags the pushed commit, waits for GitHub to build
  the draft release, signs the update feed on this PC, and publishes the release.

.DESCRIPTION
  The files also land in installer_output\. Installed copies see the update only after
  you upload them to holostack.in, latest.json last (docs/RELEASING.md).
  Running it again continues from whatever is already done.

.EXAMPLE
  .\publish-release.ps1 -Version 3.1.1
#>
param([Parameter(Mandatory)][string]$Version, [string]$Notes = "")

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
. .\release-lib.ps1

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3" }
$tag = "v$Version"
if (-not $Notes) { $Notes = Get-UpdateNotes $Version }

# The repository's owner, whichever gh account is active.
$env:GH_TOKEN = gh auth token --user harsha2805
if ($LASTEXITCODE -or -not $env:GH_TOKEN) { throw "gh isn't signed in as harsha2805. Run: gh auth login" }

try {
    # stderr becomes an exception under 'Stop' in Windows PowerShell; ask through cmd.
    function Get-ReleaseState {
        $s = cmd /c "gh release view $tag --repo $ReleaseRepo --json isDraft --jq .isDraft 2>nul"
        if ($LASTEXITCODE) { return 'missing' }
        if ($s -eq 'true') { return 'draft' }
        return 'published'
    }

    # Fail before tagging if this PC can't sign the feed.
    dotnet run --project SmartAwake.FeedSigner -- check
    if ($LASTEXITCODE) { throw "Update signing key check failed (see docs/RELEASING.md)" }

    $state = Get-ReleaseState
    if ($state -eq 'published') { Write-Host "$tag is already published."; return }

    if ($state -eq 'missing') {
        if (git status --porcelain) { throw "Uncommitted changes. Commit and push them first." }
        cmd /c "git fetch -q --tags origin 2>&1"
        if ($LASTEXITCODE) { throw "git fetch failed" }
        $head = git rev-parse HEAD
        if ($head -ne (git rev-parse origin/main)) { throw "HEAD isn't what's on origin/main. Push first." }
        [xml]$project = Get-Content SmartAwake\SmartAwake.csproj
        $built = ($project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
        if ($built -ne $Version) { throw "SmartAwake.csproj says $built, not $Version." }
        $heading = Select-String -Path CHANGELOG.md -Pattern "^## \[$([regex]::Escape($Version))\]" | Select-Object -First 1
        if ($heading.Line -notmatch '\d{4}-\d{2}-\d{2}') { throw "CHANGELOG.md: put the release date in the [$Version] heading, commit and push." }

        if (-not (git ls-remote --tags origin "refs/tags/$tag")) {
            if (-not (git tag -l $tag)) { git tag $tag $head }
            elseif ((git rev-list -n 1 $tag) -ne $head) { throw "A local tag $tag points elsewhere." }
            cmd /c "git push -q origin $tag 2>&1"
            if ($LASTEXITCODE) { throw "Pushing $tag failed" }
        }

        $id = $null
        foreach ($i in 1..30) {
            $id = cmd /c "gh run list --repo $ReleaseRepo --workflow release.yml --branch $tag --limit 1 --json databaseId --jq .[0].databaseId 2>nul"
            if ($id) { break }
            Start-Sleep -Seconds 2
        }
        if (-not $id) { throw "GitHub hasn't started a build for $tag." }
        Write-Host "Waiting for https://github.com/$ReleaseRepo/actions/runs/$id"
        cmd /c "gh run watch $id --repo $ReleaseRepo --exit-status --interval 15 >nul 2>&1"
        if ($LASTEXITCODE) { throw "The build failed: https://github.com/$ReleaseRepo/actions/runs/$id" }
        if ((Get-ReleaseState) -ne 'draft') { throw "The build finished but left no draft release." }
    }

    $out = "installer_output"
    New-Item -ItemType Directory -Force $out | Out-Null
    Move-OldReleaseFiles $out $Version
    $files = "SmartAwake_Setup_$Version.exe", "SmartAwake_${Version}_Portable.zip", "SmartAwake_${Version}_Portable_Lite.zip"
    $patterns = ($files + "SHA256SUMS.txt" | ForEach-Object { "--pattern $_" }) -join ' '
    cmd /c "gh release download $tag --repo $ReleaseRepo --dir $out --clobber $patterns 2>&1"
    if ($LASTEXITCODE) { throw "Downloading the draft's files failed" }

    $sums = @{}
    foreach ($line in Get-Content "$out\SHA256SUMS.txt") { $hash, $name = $line -split '\s+', 2; $sums[$name] = $hash }
    foreach ($f in $files) {
        if (-not $sums[$f] -or (Get-FileHash "$out\$f" -Algorithm SHA256).Hash -ne $sums[$f]) { throw "$f doesn't match SHA256SUMS.txt" }
    }

    Write-UpdateFeed $Version $out $Notes
    cmd /c "gh release upload $tag $out\latest.json --repo $ReleaseRepo --clobber 2>&1"
    if ($LASTEXITCODE) { throw "Attaching latest.json failed" }
    cmd /c "gh release edit $tag --repo $ReleaseRepo --draft=false --latest 2>&1"
    if ($LASTEXITCODE) { throw "Publishing the release failed" }
    Write-Host "Published https://github.com/$ReleaseRepo/releases/tag/$tag" -ForegroundColor Green
    Write-Host "Now upload the files in $out to $ReleaseSite/, latest.json last." -ForegroundColor Yellow
} finally {
    Remove-Item Env:GH_TOKEN -ErrorAction SilentlyContinue
}
