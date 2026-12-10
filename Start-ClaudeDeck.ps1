#Requires -Version 5.1
<#
.SYNOPSIS
    Moves this PC from the retired browser version of Claude Deck to the Claude Deck app.

.DESCRIPTION
    Claude Deck 2.0.0 retired the browser version (the Node server and its Edge window). Its
    "Start Claude Deck" shortcuts and its "Claude Deck" sign-in task still run this script, so
    after an update this is where they land. It:

      1. stops a browser-version server that is still running (both versions keep the same
         session list, so only one may run);
      2. removes the "Start Claude Deck" shortcuts and the older Startup-folder shortcut;
      3. opens a PowerShell window that installs the Claude Deck app
         (Start-ClaudeDeckApp.ps1 -Install: builds it, makes its "Claude Deck" shortcuts and
         starts it);
      4. removes the "Claude Deck" sign-in task.

    It accepts the switches the browser version took, so its shortcuts and sign-in task keep
    working. With -Uninstall it does steps 1, 2 and 4 only. Your data folder
    (%LOCALAPPDATA%\ClaudeDeck) is kept: the app reads the same files.

.EXAMPLE
    .\Start-ClaudeDeck.ps1

.EXAMPLE
    .\Start-ClaudeDeck.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [switch]$Install,
    [switch]$Uninstall,
    [switch]$InstallShortcut,
    [switch]$InstallStartup,
    [switch]$RemoveStartup,
    [switch]$Service,
    [switch]$NoWindow,
    [switch]$Foreground
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$appScript = Join-Path $root 'Start-ClaudeDeckApp.ps1'
$powershellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'ClaudeDeck'
$taskName = 'Claude Deck'
# The browser version's shortcuts. The app's own are named "Claude Deck" and stay.
$browserShortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Start Claude Deck.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Start Claude Deck.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Startup')) 'Claude Deck.lnk')
)

# 1. A browser-version server records its port and process in runtime.json and its access token
# in secret.json. Ask it to stop, as its own -Uninstall did.
$runtime = Join-Path $dataDir 'runtime.json'
$secret = Join-Path $dataDir 'secret.json'
if ((Test-Path -LiteralPath $runtime) -and (Test-Path -LiteralPath $secret)) {
    try {
        $rt = Get-Content -LiteralPath $runtime -Raw | ConvertFrom-Json
        if (Get-Process -Id $rt.pid -ErrorAction SilentlyContinue) {
            $token = (Get-Content -LiteralPath $secret -Raw | ConvertFrom-Json).token
            Invoke-RestMethod -Method Post -Uri ('http://127.0.0.1:{0}/api/shutdown' -f $rt.port) -Headers @{ 'x-deck-token' = $token } | Out-Null
            Write-Output 'Stopped the browser version of Claude Deck.'
        }
    } catch {
        Write-Warning "Could not stop the browser version of Claude Deck: $($_.Exception.Message) If its window is still open, close it before using the app."
    }
}

# 2. Its shortcuts.
foreach ($p in $browserShortcuts) {
    if (Test-Path -LiteralPath $p) {
        Remove-Item -LiteralPath $p -Force
        Write-Output "Removed $p"
    }
}

# 3. The app. In its own window, so its questions and progress show even when this script runs
# hidden (from the old shortcuts or the sign-in task).
if (-not $Uninstall) {
    Write-Output 'Opening a window that installs the Claude Deck app.'
    Start-Process -FilePath $powershellExe -ArgumentList @('-NoProfile', '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', ('"{0}"' -f $appScript), '-Install') -WorkingDirectory $root
}

# 4. The sign-in task, last: this script may be running as that task.
try {
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        Write-Output "Removed the '$taskName' sign-in task."
    }
} catch {
    Write-Warning "Could not remove the '$taskName' sign-in task: $($_.Exception.Message) Remove it in Task Scheduler."
}

Write-Output "Your Claude Deck data is still in $dataDir. If you installed the browser version as an app from Edge, remove it from edge://apps."
