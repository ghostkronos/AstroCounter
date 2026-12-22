# Installs the app silently, starts it, and removes it again. Meant for the build server, not for a computer in use.
param([string]$Setup, [string]$Version)
$ErrorActionPreference = 'Stop'
$place = Join-Path $env:RUNNER_TEMP 'AstroCounter place'
$env:ASTROCOUNTER_DATA = Join-Path $env:RUNNER_TEMP 'data'

$p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/DIR=`"$place`"" -PassThru -Wait
if ($p.ExitCode) { throw "Setup ended with $($p.ExitCode)" }
$exe = Join-Path $place 'AstroCounter.UI.exe'
$found = (Get-Item $exe).VersionInfo.FileVersion
if ($found -ne "$Version.0") { throw "Installed $found instead of $Version" }
$entry = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C1B7E0B-6A53-4C0B-9E0D-3B1D6E5B2A41}_is1'
if ($entry.DisplayVersion -ne $Version) { throw 'Windows does not list the app' }

$app = Start-Process $exe -PassThru
Start-Sleep 25
$app.Refresh()
if ($app.HasExited) { throw "The app ended by itself with $($app.ExitCode)" }
"Window: $($app.MainWindowTitle)"
if ($app.MainWindowTitle -ne 'AstroCounter') { throw 'The window did not open' }
$log = Join-Path $env:ASTROCOUNTER_DATA 'errors.log'
if (Test-Path $log) { Get-Content $log; throw 'The app reported an error' }
[void]$app.CloseMainWindow()
if (-not $app.WaitForExit(20000)) { throw 'The app did not close' }

Start-Process (Join-Path $place 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
for ($i = 0; $i -lt 30 -and (Test-Path $exe); $i++) { Start-Sleep 1 }
if (Test-Path $exe) { throw 'The app was not removed' }
'Installed, started, closed and removed.'
exit 0
