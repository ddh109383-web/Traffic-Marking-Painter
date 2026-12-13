param(
    [ValidateSet('Publish', 'NewVersion', 'Update')]
    [string]$Action = 'Publish',
    [switch]$DryRun,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'

Push-Location $PSScriptRoot
try {
    if (-not $SkipBuild) {
        & (Join-Path $PSScriptRoot 'Build.ps1') -PostProcess
        if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    }

    $srcDir = Join-Path $PSScriptRoot 'bin/Release/net48'
    $stageDir = Join-Path $PSScriptRoot 'bin/PublishContent'
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Force $stageDir | Out-Null

    $runtimeFiles = @('JunctionMarkings.dll', 'JunctionMarkings.mjs', 'JunctionMarkings.svg')
    foreach ($name in $runtimeFiles) {
        $f = Join-Path $srcDir $name
        if (-not (Test-Path -LiteralPath $f)) { throw "Missing build artifact: $f" }
        Copy-Item -LiteralPath $f -Destination (Join-Path $stageDir $name) -Force
    }
    $burstDll = Join-Path $srcDir 'JunctionMarkings_win_x86_64.dll'
    if (Test-Path -LiteralPath $burstDll) {
        Copy-Item -LiteralPath $burstDll -Destination (Join-Path $stageDir 'JunctionMarkings_win_x86_64.dll') -Force
    }

    $configPath = Join-Path $PSScriptRoot 'Properties/PublishConfiguration.xml'
    if (-not (Test-Path -LiteralPath $configPath)) { throw "Missing $configPath" }

    [xml]$cfg = Get-Content -Raw -LiteralPath $configPath -Encoding UTF8
    $modId = $cfg.Publish.ModId.Value
    if ($Action -ne 'Publish' -and [string]::IsNullOrWhiteSpace($modId)) {
        throw "PublishConfiguration.xml <ModId> is empty; use -Action Publish for first upload or fill ModId first."
    }
    if ($Action -eq 'Publish' -and -not [string]::IsNullOrWhiteSpace($modId)) {
        throw "PublishConfiguration.xml already has ModId=$modId; use -Action NewVersion or -Action Update instead."
    }

    Write-Output "Staged clean Paradox Mods content folder: $stageDir"
    Get-ChildItem -LiteralPath $stageDir | Select-Object Name, Length | Format-Table -AutoSize

    if ($DryRun) {
        Write-Output "DryRun complete. Ready to publish with: .\Publish.ps1 -Action $Action"
        return
    }

    $publisher = [Environment]::GetEnvironmentVariable('CSII_MODPUBLISHERPATH', 'User')
    if ([string]::IsNullOrWhiteSpace($publisher) -or -not (Test-Path -LiteralPath $publisher)) {
        throw 'Missing CSII_MODPUBLISHERPATH. Install the CS2 Modding Toolchain in-game first.'
    }

    Write-Output "Running ModPublisher $Action ..."
    & $publisher $Action $configPath -c $stageDir -v
    if ($LASTEXITCODE -ne 0) { throw "ModPublisher $Action failed (exit code $LASTEXITCODE)." }
}
finally {
    Pop-Location
}
