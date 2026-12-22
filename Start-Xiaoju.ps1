# Build the Windows desktop app locally and open the project chat.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src'
$exe = Join-Path $source '拾进文件柜.exe'
if (Get-Process -Name '拾进文件柜' -ErrorAction SilentlyContinue) {
    Write-Host '小橘已在运行。请点击桌面小橘，或从右键菜单退出后再重新编译。'
    return
}
$python = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) { $python = 'python.exe' }
& $python -c 'import sys; sys.exit(0 if sys.version_info >= (3,10) else 1)'
if ($LASTEXITCODE -ne 0) { throw 'Python 3.10 or newer is required.' }
& (Join-Path $source 'BuildCabinet.ps1') -OutputPath $exe
Start-Process -FilePath $exe -WorkingDirectory $source -ArgumentList '--chat'
