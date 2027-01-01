<#
.SYNOPSIS
  Builds and runs every test suite. The independent ones run at the same time; the
  tray suite runs alone afterwards: its strict native handle count failed once when
  run beside the others (cause unknown) and passes on its own.
.PARAMETER Extended
  Adds the real-time idle-grace checks (about 2.5 minutes).
.PARAMETER SkipTasks
  Leaves out the task picker suite, which needs a normal desktop session.
#>
param([switch]$Extended, [switch]$SkipTasks)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
foreach ($project in "SmartAwake.Tests", "SmartAwake.ThemeTests") {
    dotnet build $project --nologo -v quiet
    if ($LASTEXITCODE) { throw "Building $project failed" }
}

$logs = Join-Path $PSScriptRoot ".buildtmp\test-logs"
New-Item -ItemType Directory -Force $logs | Out-Null

function Start-Suite([string]$Name, [string]$Project, [string]$Arguments) {
    $p = Start-Process dotnet "run --no-build --project $Project -- $Arguments" -PassThru -NoNewWindow `
        -RedirectStandardOutput "$logs\$Name.log" -RedirectStandardError "$logs\$Name.err"
    $null = $p.Handle   # keeps ExitCode readable in Windows PowerShell
    [pscustomobject]@{ Name = $Name; Process = $p }
}

$script:failed = @()
function Wait-Suite($Suite) {
    if (-not $Suite.Process.WaitForExit(300000)) { $Suite.Process.Kill(); $code = 'timeout' }
    else { $Suite.Process.WaitForExit(); $code = $Suite.Process.ExitCode }
    if ($code -eq 0) { Write-Host "PASS  $($Suite.Name)" -ForegroundColor Green; return }
    $script:failed += $Suite.Name
    Write-Host "FAIL  $($Suite.Name) ($code)" -ForegroundColor Red
    Get-Content "$logs\$($Suite.Name).log", "$logs\$($Suite.Name).err" -Tail 25
}

$engine = if ($Extended) { "--extended" } else { "" }
$suites = @(Start-Suite engine SmartAwake.Tests $engine)
foreach ($name in "settings", "screensaver", "scheduler", "update", "startup", "network") { $suites += Start-Suite $name SmartAwake.Tests "--$name" }
if (-not $SkipTasks) { $suites += Start-Suite tasks SmartAwake.Tests "--tasks" }
$suites += Start-Suite theme SmartAwake.ThemeTests ""
foreach ($suite in $suites) { Wait-Suite $suite }
Wait-Suite (Start-Suite tray SmartAwake.Tests "--tray")

if ($script:failed) { throw "Failed: $($script:failed -join ', ') (logs in $logs)" }
Write-Host "All suites passed." -ForegroundColor Green
