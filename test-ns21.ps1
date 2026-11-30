# Runs Jint.Tests.DevTools against the netstandard2.1 assets of Jint.DevTools and Jint (what AOT hosts
# such as Unity consume), on the net10.0 runtime (upstream dropped the net8.0 test leg in #4373). Log goes next to the artifacts: artifacts/test-ns21.log.
param(
  [string]$SdkRoot = "",
  [string]$Filter = ""
)
$ErrorActionPreference = "Continue"
if ($SdkRoot) {
  if (-not (Test-Path "$SdkRoot\dotnet.exe")) { throw "no dotnet.exe in -SdkRoot $SdkRoot (pass a dotnet root with the SDK global.json asks for)" }
  $env:PATH = "$SdkRoot;$env:PATH"; $env:DOTNET_ROOT = $SdkRoot
} elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "no dotnet on PATH: pass -SdkRoot <a dotnet root>" }
$repo = Split-Path -Parent $MyInvocation.MyCommand.Path
$args = @("test", "--project", "$repo\Jint.Tests.DevTools\Jint.Tests.DevTools.csproj", "-c", "Release", "-f", "net10.0", "-p:UseNetStandardBuild=true")
if ($Filter) { $args += @("--filter", $Filter) }
# From this folder, whatever the caller's: its global.json picks the SDK line and the Microsoft.Testing.Platform runner that
# `--project` belongs to. Run from elsewhere, `dotnet test` falls back to VSTest, which rejects `--project` (MSB1001) and which
# the .NET 10 SDK no longer runs (2026-11-30).
New-Item -ItemType Directory -Force "$repo\artifacts" | Out-Null
Push-Location $repo
try { & dotnet @args 2>&1 | Tee-Object -FilePath "$repo\artifacts\test-ns21.log" } finally { Pop-Location }
