# Builds (if needed) and starts samples/NsHost detached, logging to artifacts/nshost.log.
# NsHost serves CDP on 127.0.0.1:<Port> (-Port, default 9304)
# and pumps jint-loop.js.
#   .\run-nshost.ps1              start (builds the ns2.1 assets + the host first)
#   .\run-nshost.ps1 -Stop        stop
param(
  [switch]$Stop,
  [string]$Script = "",
  [int]$Port = 9304,
  [string]$SdkRoot = ""
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $MyInvocation.MyCommand.Path
$pidFile = "$repo\artifacts\nshost.pid"
$log = "$repo\artifacts\nshost.log"

if ($Stop) {
  if (Test-Path $pidFile) {
    $p = Get-Content $pidFile
    taskkill /PID $p /T /F 2>$null | Out-Null
    Remove-Item $pidFile -Force
    Write-Host "stopped $p"
  } else { Write-Host "not running" }
  return
}

if ($SdkRoot) {
  if (-not (Test-Path "$SdkRoot\dotnet.exe")) { throw "no dotnet.exe in -SdkRoot $SdkRoot (pass a dotnet root with the SDK global.json asks for)" }
  $env:PATH = "$SdkRoot;$env:PATH"; $env:DOTNET_ROOT = $SdkRoot
} elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "no dotnet on PATH: pass -SdkRoot <a dotnet root>" }
# NsHost targets net8.0; with DOTNET_ROOT at the SDK folder (11.0 runtime only) it runs on 11.0.
if (-not $env:DOTNET_ROLL_FORWARD) { $env:DOTNET_ROLL_FORWARD = "Major" }
& "$repo\build-ns21.ps1" -SdkRoot $SdkRoot | Out-Null
dotnet build "$repo\samples\NsHost\NsHost.csproj" -c Release | Out-Null
if ($LASTEXITCODE -ne 0) { throw "NsHost build failed" }

$exe = "$repo\artifacts\bin\NsHost\release\NsHost.exe"
if (-not $Script) { $Script = "$repo\samples\NsHost\jint-loop.js" }
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
if (Test-Path $log) { Remove-Item $log -Force }
$proc = Start-Process -FilePath $exe -ArgumentList @("`"$Script`"", "$Port") -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
Set-Content $pidFile $proc.Id
Start-Sleep -Seconds 2
Write-Host "NsHost pid $($proc.Id); log $log"
Get-Content $log
