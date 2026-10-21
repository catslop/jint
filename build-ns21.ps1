# Builds Jint.DevTools for netstandard2.1 with a Roslyn new enough for this repo (SDK 10.0.4xx; the
# repo's Jint.SourceGenerators is compiled against Microsoft.CodeAnalysis 5.9, which the 10.0.1xx SDKs'
# compiler refuses to load). Pass -SdkRoot to point at any dotnet root that has SDK >= 10.0.400.
param(
  [string]$SdkRoot = "",
  [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
if ($SdkRoot) {
  if (-not (Test-Path "$SdkRoot\dotnet.exe")) { throw "no dotnet.exe in -SdkRoot $SdkRoot (pass a dotnet root with the SDK global.json asks for)" }
  $env:PATH = "$SdkRoot;$env:PATH"; $env:DOTNET_ROOT = $SdkRoot
} elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "no dotnet on PATH: pass -SdkRoot <a dotnet root>" }
$repo = Split-Path -Parent $MyInvocation.MyCommand.Path
dotnet build "$repo\Jint.DevTools\Jint.DevTools.csproj" -c $Configuration -f netstandard2.1
Write-Host "Output: $repo\artifacts\bin\Jint.DevTools\$($Configuration.ToLower())_netstandard2.1\"
