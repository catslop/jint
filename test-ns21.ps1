# Runs Jint.Tests.DevTools against the netstandard2.1 assets of Jint.DevTools and Jint (what AOT hosts
# such as Unity consume), on a .NET runtime the test project targets (net10.0;net11.0 since upstream #4373). The default is net11.0:
# the SDK global.json asks for (11.0.100) ships that runtime, and a folder copy of it has no other; pass -Framework net10.0
# where a 10.0 runtime is installed beside it. Log goes next to the artifacts: artifacts/test-ns21.log.
param(
  [string]$SdkRoot = "",
  [string]$Filter = "",
  [string]$Framework = "net11.0"
)
$ErrorActionPreference = "Continue"
if ($SdkRoot) {
  if (-not (Test-Path "$SdkRoot\dotnet.exe")) { throw "no dotnet.exe in -SdkRoot $SdkRoot (pass a dotnet root with the SDK global.json asks for)" }
  $env:PATH = "$SdkRoot;$env:PATH"; $env:DOTNET_ROOT = $SdkRoot
} elseif (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "no dotnet on PATH: pass -SdkRoot <a dotnet root>" }
# Some tests start Jint.Repl, built for net10.0 only; a dotnet root with only the 11.0 runtime (the SDK folder) runs it on 11.0.
if (-not $env:DOTNET_ROLL_FORWARD) { $env:DOTNET_ROLL_FORWARD = "Major" }
$repo = Split-Path -Parent $MyInvocation.MyCommand.Path
$args = @("test", "--project", "$repo\Jint.Tests.DevTools\Jint.Tests.DevTools.csproj", "-c", "Release", "-f", $Framework, "-p:UseNetStandardBuild=true")
if ($Filter) { $args += @("--filter", $Filter) }
# From this folder, whatever the caller's: its global.json picks the SDK line and the Microsoft.Testing.Platform runner that
# `--project` belongs to. Run from elsewhere, `dotnet test` falls back to VSTest, which rejects `--project` (MSB1001) and which
# the .NET 10 SDK no longer runs (2026-11-30).
New-Item -ItemType Directory -Force "$repo\artifacts" | Out-Null
Push-Location $repo
try { & dotnet @args 2>&1 | Tee-Object -FilePath "$repo\artifacts\test-ns21.log" } finally { Pop-Location }
