# ValSens 啟動腳本：建置並執行，資料存在本專案的 data\ 資料夾
# 用法：.\run.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'build\app'
& (Join-Path $root 'dev.ps1') dotnet build (Join-Path $root 'src\ValSens.App') -c Release -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { Write-Host '建置失敗' -ForegroundColor Red; exit 1 }
& (Join-Path $out 'ValSens.exe') --data (Join-Path $root 'data')
