<#
  隔離的開發環境包裝器。
  用法：  .\dev.ps1 dotnet build
          .\dev.ps1 dotnet test

  所有 .NET / NuGet / MSBuild 的檔案都寫在專案內的 .tools\，不修改系統 PATH、登錄檔或使用者資料夾。
  環境變數只在本次指令執行期間生效，結束後還原。
  移除整個開發環境：刪除 .tools\ 資料夾即可。
#>
$ErrorActionPreference = 'Stop'
$T = Join-Path $PSScriptRoot '.tools'

$vars = [ordered]@{
  DOTNET_ROOT                           = "$T\dotnet"
  PATH                                  = "$T\dotnet;$env:PATH"
  DOTNET_CLI_HOME                       = "$T\home"
  APPDATA                               = "$T\appdata\Roaming"   # NuGet.Config 寫在這裡
  LOCALAPPDATA                          = "$T\appdata\Local"
  NUGET_PACKAGES                        = "$T\nuget\packages"
  NUGET_HTTP_CACHE_PATH                 = "$T\nuget\http-cache"
  NUGET_PLUGINS_CACHE_PATH              = "$T\nuget\plugins-cache"
  NUGET_SCRATCH                         = "$T\nuget\scratch"
  DOTNET_MULTILEVEL_LOOKUP              = '0'   # 不使用系統安裝的 .NET
  DOTNET_CLI_TELEMETRY_OPTOUT           = '1'
  DOTNET_NOLOGO                         = '1'
  DOTNET_SKIP_FIRST_TIME_EXPERIENCE     = '1'
  DOTNET_ADD_GLOBAL_TOOLS_TO_PATH       = '0'
  DOTNET_GENERATE_ASPNET_CERTIFICATE    = '0'
  DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
  MSBUILDDISABLENODEREUSE               = '1'   # 建置完不留背景程序
}

if ($args.Count -eq 0) { Write-Host '用法：.\dev.ps1 <指令> [參數...]   例：.\dev.ps1 dotnet build'; exit 1 }

$saved = @{}
foreach ($k in $vars.Keys) {
  $saved[$k] = [Environment]::GetEnvironmentVariable($k, 'Process')
  [Environment]::SetEnvironmentVariable($k, $vars[$k], 'Process')
}
foreach ($d in @("$T\appdata\Roaming", "$T\appdata\Local", "$T\home")) { New-Item -ItemType Directory -Force $d | Out-Null }

try {
  $cmd = $args[0]
  $rest = @($args | Select-Object -Skip 1)
  & $cmd @rest
  $code = $LASTEXITCODE
} finally {
  foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k], 'Process') }
}
exit $code
