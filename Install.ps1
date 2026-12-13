param([string]$ModRoot = [Environment]::GetEnvironmentVariable('CSII_LOCALMODSPATH', 'User'))
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ModRoot)) { throw 'Missing CSII_LOCALMODSPATH.' }
if (Get-Process Cities2 -ErrorAction SilentlyContinue) { throw '请先保存并退出 Cities: Skylines II 再安装。' }

$source = Join-Path $PSScriptRoot 'bin/Release/net48'
$dest = Join-Path ([IO.Path]::GetFullPath($ModRoot)) 'JunctionMarkings'
New-Item -ItemType Directory -Force $dest | Out-Null

foreach ($name in @('JunctionMarkings.dll', 'JunctionMarkings.mjs', 'JunctionMarkings.svg')) {
    $f = Join-Path $source $name
    if (!(Test-Path -LiteralPath $f)) { throw "缺少构建产物: $f，请先运行 Build.ps1" }
    Copy-Item -LiteralPath $f -Destination (Join-Path $dest $name) -Force
}
if (Test-Path -LiteralPath (Join-Path $source 'JunctionMarkings_win_x86_64.dll')) {
    Copy-Item -LiteralPath (Join-Path $source 'JunctionMarkings_win_x86_64.dll') -Destination (Join-Path $dest 'JunctionMarkings_win_x86_64.dll') -Force
}
Write-Output "Installed JunctionMarkings to $dest"
