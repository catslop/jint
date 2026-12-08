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
  if (-not (Test-Path "$SdkRoot\dotnet.exe")) { Write-Host "test-ns21: no dotnet.exe in $SdkRoot (pass -SdkRoot: a dotnet root with SDK >= 11.0.100)"; exit 2 }
  $env:PATH = "$SdkRoot;$env:PATH"; $env:DOTNET_ROOT = $SdkRoot; $dotnet = "$SdkRoot\dotnet.exe"
} else {
  # No -SdkRoot: the dotnet on PATH, named in the first log line.
  $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
  if (-not $dotnet) { Write-Host "test-ns21: no dotnet on PATH (pass -SdkRoot: a dotnet root with SDK >= 11.0.100)"; exit 2 }
}
# Some tests start Jint.Repl, built for net10.0 only; a dotnet root with only the 11.0 runtime (the SDK folder) runs it on 11.0.
if (-not $env:DOTNET_ROLL_FORWARD) { $env:DOTNET_ROLL_FORWARD = "Major" }
$repo = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = "$repo\artifacts\test-ns21.log"
$testArgs = @("test", "--project", "$repo\Jint.Tests.DevTools\Jint.Tests.DevTools.csproj", "-c", "Release", "-f", $Framework, "-p:UseNetStandardBuild=true")
if ($Filter) { $testArgs += @("--filter", $Filter) }
# From this folder, whatever the caller's: its global.json picks the SDK line and the Microsoft.Testing.Platform runner that
# `--project` belongs to. Run from elsewhere, `dotnet test` falls back to VSTest, which rejects `--project` (MSB1001) and which
# the .NET 10 SDK no longer runs (2026-11-30).
New-Item -ItemType Directory -Force "$repo\artifacts" | Out-Null
Push-Location $repo
try {
  # What ran it, first in the log: a run that finds no tests is told apart from one on another dotnet or environment.
  $sdkVersion = (& $dotnet --version 2>&1) -join " "
  $vars = (Get-ChildItem env: | Where-Object { $_.Name -match '^(DOTNET_|MSBUILD|MSBuild|NUGET_|VSTEST|TESTINGPLATFORM|Configuration$|Platform$|TargetFramework)' } | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join "; "
  "test-ns21: dotnet $sdkVersion from $dotnet, -f $Framework; $vars" | Tee-Object -FilePath $log
  # Restore first, on its own. `dotnet test` decides which projects are test projects from an evaluation made before its own
  # restore: in a checkout whose obj\ still holds an older restore (other target frameworks, e.g. after the pin moved), the
  # test project is not one yet, and dotnet test says "No test projects were found." and exits 0 (2026-12-08).
  & $dotnet restore "$repo\Jint.Tests.DevTools\Jint.Tests.DevTools.csproj" -p:UseNetStandardBuild=true -v q -nologo 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $log -Append
  if ($LASTEXITCODE -ne 0) { Write-Host "test-ns21: FAILED: restore exited $LASTEXITCODE"; exit $LASTEXITCODE }
  & $dotnet @testArgs 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $log -Append
  $code = $LASTEXITCODE
} finally { Pop-Location }
# Fail loudly when no test ran, whatever dotnet's exit code says ("No test projects were found." exits 0).
$text = Get-Content $log -Raw
if ($text -notmatch '(?m)^\s*total:\s*[1-9]\d*\s*$') {
  Write-Host "test-ns21: FAILED: no test ran (no 'total: N' line in $log; dotnet exit $code)"
  exit $(if ($code) { $code } else { 3 })
}
exit $code
