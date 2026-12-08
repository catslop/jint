# Builds Jint.DevTools for netstandard2.1 with the SDK this repo's global.json asks for (11.0.100 or later
# in the 11.0 line; Jint.SourceGenerators is compiled against Microsoft.CodeAnalysis 5.12, which an older
# SDK's compiler refuses to load). Pass -SdkRoot to point at any dotnet root that has SDK >= 11.0.100.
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
