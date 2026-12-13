param([switch]$PostProcess)
$ErrorActionPreference = 'Stop'
$env:MSBuildEnableWorkloadResolver = 'false'

& dotnet build (Join-Path $PSScriptRoot 'JunctionMarkings.csproj') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'JunctionMarkings 编译失败' }

$outDir = Join-Path $PSScriptRoot 'bin/Release/net48'
if ($PostProcess) {
    $processor = [Environment]::GetEnvironmentVariable('CSII_MODPOSTPROCESSORPATH', 'User')
    $unityProject = [Environment]::GetEnvironmentVariable('CSII_UNITYMODPROJECTPATH', 'User')
    $managed = [Environment]::GetEnvironmentVariable('CSII_MANAGEDPATH', 'User')
    $logDir = Join-Path $PSScriptRoot 'obj'
    New-Item -ItemType Directory -Force $logDir | Out-Null
    $logOut = Join-Path $logDir 'ilpp-out.log'
    $logErr = Join-Path $logDir 'ilpp-err.log'

    $arguments = @('PostProcess', (Join-Path $outDir 'JunctionMarkings.dll'), '-u', $unityProject)
    foreach ($ref in Get-ChildItem -LiteralPath $managed -Filter '*.dll') { $arguments += @('-r', $ref.FullName) }
    $arguments += @('-p', 'Windows', '-v')
    $quotedArgs = ($arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '

    $proc = Start-Process -FilePath $processor -ArgumentList $quotedArgs -NoNewWindow -PassThru -RedirectStandardOutput $logOut -RedirectStandardError $logErr
    $exited = $proc.WaitForExit(45000)
    if (-not $exited) {
        try { $proc.Kill() } catch {}
    }
    $ilLog = (Get-Content -Raw -LiteralPath $logOut -ErrorAction SilentlyContinue) + "`n" + (Get-Content -Raw -LiteralPath $logErr -ErrorAction SilentlyContinue)
    if ($ilLog -notmatch 'Assembly post processed') {
        Write-Output $ilLog
        throw '官方 ModPostProcessor IL 后处理失败'
    }
    if (-not $exited -or $proc.ExitCode -ne 0) {
        Write-Warning 'IL 后处理（Entities/Jobs/Versioning）已完成；本模组无 Burst 作业，忽略 Burst AOT 阶段异常。'
    }
}

Copy-Item (Join-Path $PSScriptRoot 'UI/JunctionMarkings.mjs') (Join-Path $outDir 'JunctionMarkings.mjs') -Force
Copy-Item (Join-Path $PSScriptRoot 'UI/JunctionMarkings.svg') (Join-Path $outDir 'JunctionMarkings.svg') -Force
Write-Output "Build succeeded: $outDir"
