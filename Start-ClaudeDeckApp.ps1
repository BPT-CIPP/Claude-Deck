#Requires -Version 5.1
<#
.SYNOPSIS
    Builds and starts the Claude Deck app, and installs or removes it on this PC.

.DESCRIPTION
    Claude Deck is a Windows program built from this folder: ClaudeDeck.exe, in the "app" folder
    beside this script. With no switches, this script builds it if it has not been built yet, or
    builds it again if its source changed since the last build (unless it is running), then
    starts it. Starting it again while it runs shows the window that is already open.

    To set Claude Deck up on a PC, run this once with -Install.

    WHERE THIS FOLDER HAS TO BE. Many managed PCs run a Microsoft Defender attack surface
    reduction rule that blocks programs Windows has not seen before, and a program built on your
    own PC is always one of those. Keep this folder under a location your organization's Defender
    policy excludes from that rule, and Claude Deck is built and runs there. If Windows answers
    "Access is denied" when the program starts, this folder is outside such a location: move or
    clone it into one and run -Install again. Ask whoever manages Defender on your PC which
    folders those are.

.PARAMETER Install
    Sets Claude Deck up for the current user: checks for the .NET 8 SDK (which builds it) and
    Claude Code, offers to install a missing one (.NET with winget, Claude Code with its official
    installer), signs Claude Code in if needed, builds Claude Deck, creates the "Claude Deck"
    shortcuts, and starts it.

.PARAMETER Uninstall
    Removes the shortcuts and the start-with-Windows entry. Keeps your data folder
    (%LOCALAPPDATA%\ClaudeDeck), the built program, and Claude Code's own files.

.PARAMETER Build
    Builds Claude Deck again from this folder's source. Close Claude Deck first.

.PARAMETER Update
    Builds Claude Deck again after its source was updated, then starts it. This is what
    "Update and restart" in Claude Deck runs. With -WaitFor, it first waits for that process
    (the Claude Deck being replaced) to end.

.PARAMETER WaitFor
    The id of a process to wait for before -Update builds.

.PARAMETER InstallShortcut
    Creates "Claude Deck" shortcuts on the desktop and in the Start menu. They start the program
    itself, so the taskbar button they give can be pinned.

.PARAMETER InstallStartup
    Starts Claude Deck each time you sign in to Windows (an entry under your own account's
    "Run" key in the registry, the same one Claude Deck Preferences turns on and off).

.PARAMETER RemoveStartup
    Removes the start-with-Windows entry.

.EXAMPLE
    .\Start-ClaudeDeckApp.ps1 -Install

.EXAMPLE
    .\Start-ClaudeDeckApp.ps1
#>
[CmdletBinding()]
param(
    [switch]$Install,
    [switch]$Uninstall,
    [switch]$Build,
    [switch]$Update,
    [int]$WaitFor = 0,
    [switch]$InstallShortcut,
    [switch]$InstallStartup,
    [switch]$RemoveStartup
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\ClaudeDeck.App\ClaudeDeck.App.csproj'
$appDir = Join-Path $root 'app'
$exe = Join-Path $appDir 'ClaudeDeck.exe'
# Written after each build, dated when that build started: source changed after it is newer.
$stamp = Join-Path $appDir 'built-from-source.txt'
# What the program is built from: its two projects, and the files they take from public\.
$sources = @((Join-Path $root 'src\ClaudeDeck.App'), (Join-Path $root 'src\ClaudeDeck.Core'), (Join-Path $root 'public\vendor'), (Join-Path $root 'public\icons'), (Join-Path $root 'package.json'))
$icon = Join-Path $root 'public\icons\claude-deck.ico'
$powershellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'ClaudeDeck'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'Claude Deck'
$shortcutPaths = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Claude Deck.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Claude Deck.lnk')
)
$claudeNativeExe = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
$blockedAdvice = 'Windows refused to start the program Claude Deck just built ("Access is denied"). On a managed PC that is Microsoft Defender blocking a program it has not seen before. Keep this folder under a location your organization''s Defender policy excludes from that rule, then run this script with -Install again. Ask whoever manages Defender on your PC which folders those are.'

# Reloads PATH from the registry, so programs installed while this script runs are found
# without opening a new window. Entries only this window had are kept, after the registry's.
function Update-SessionPath {
    $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $entries = New-Object System.Collections.Generic.List[string]
    foreach ($entry in (@($machinePath, $userPath, $env:Path) -join ';') -split ';') {
        if ($entry -and -not $entries.Contains($entry)) { $entries.Add($entry) }
    }
    $env:Path = $entries -join ';'
}

# Asks a yes/no question, defaulting to no, since yes installs software. Where nobody can answer
# (-NonInteractive), the answer is no.
function Read-DeckYesNo {
    param([string]$Question)
    $choices = [System.Management.Automation.Host.ChoiceDescription[]]@('&Yes', '&No')
    try {
        return ($Host.UI.PromptForChoice('', $Question, $choices, 1) -eq 0)
    } catch [System.Management.Automation.MethodInvocationException] {
        return $false
    }
}

# Offers to install a missing prerequisite with winget. The caller checks for it again afterwards.
function Install-DeckPrerequisite {
    param([string]$Name, [string]$WingetId, [string]$Url, [string]$Note)
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if (-not $winget) {
        Write-Warning "winget isn't available on this PC, so $Name can't be installed for you. Get it from $Url."
        return
    }
    if (-not (Read-DeckYesNo "Install $Name now with winget?$Note")) {
        Write-Warning "Skipped installing $Name. Get it from $Url."
        return
    }
    $wingetArgs = @('install', '--id', $WingetId, '--exact', '--source', 'winget', '--accept-source-agreements', '--accept-package-agreements')
    $proc = Start-Process -FilePath $winget.Source -ArgumentList $wingetArgs -NoNewWindow -Wait -PassThru
    if ($proc.ExitCode -ne 0) { Write-Warning "winget couldn't install $Name (exit code $($proc.ExitCode))." }
    Update-SessionPath
}

# The dotnet that can build Claude Deck: one with an SDK of version 8 or later.
function Get-DeckDotnet {
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if (-not $cmd) { return $null }
    foreach ($line in (& $cmd.Source --list-sdks 2>$null)) {
        if ($line -match '^(\d+)\.') {
            if ([int]$Matches[1] -ge 8) { return $cmd.Source }
        }
    }
    return $null
}

function Get-ClaudeCommand {
    if (Test-Path -LiteralPath $claudeNativeExe) { return $claudeNativeExe }
    $cmd = Get-Command claude -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    return $null
}

# Signs Claude Code in to the Claude plan if it isn't, so sessions can start. "claude auth status"
# exits 0 when signed in and 1 when not (Claude Code 2.1.296); it makes no model request. A version
# without the auth command is left alone: there, "claude auth status" would be taken as a prompt.
function Confirm-ClaudeSignIn {
    param([string]$Claude)
    $help = (& $Claude --help 2>&1) -join "`n"
    if ($help -notmatch '(?m)^\s+auth\s') { return }
    & $Claude auth status *> $null
    if ($LASTEXITCODE -ne 0) {
        Write-Output 'Claude Code needs to be signed in to your Claude plan before Claude Deck can start a session. Starting the sign-in: finish it in the browser window that opens.'
        & $Claude auth login --claudeai
        & $Claude auth status *> $null
    }
    if ($LASTEXITCODE -eq 0) {
        Write-Output 'Claude Code is signed in.'
    } else {
        Write-Warning 'Claude Code is not signed in yet. Before you start a session, open a terminal and run: claude auth login'
    }
}

# The Claude Deck processes running from this folder's build.
function Get-RunningDeck {
    return @(Get-Process -Name ClaudeDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
}

# Builds the program into the "app" folder. The files of a running Claude Deck are in use, so it
# has to be closed first.
function Build-Deck {
    $dotnet = Get-DeckDotnet
    if (-not $dotnet) {
        throw 'The .NET 8 SDK (or later), which builds Claude Deck, was not found. Run this script with -Install to install it, or get it from https://dotnet.microsoft.com/download, open a new PowerShell window, then run this again.'
    }
    if ((Get-RunningDeck).Count -gt 0) {
        throw 'Claude Deck is running, so its files are in use. Close it (its sessions can be resumed afterwards), then run this again.'
    }
    Write-Output 'Building Claude Deck. The first build downloads the Windows App SDK from nuget.org and can take a few minutes.'
    $started = Get-Date
    # The output folder is given with a separator at its end: the build joins some file names
    # straight onto it, and without one they land beside the folder (appApp.xbf) and the program
    # starts with no window.
    & $dotnet build $project -c Release -o ($appDir + '/') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The build did not finish (dotnet build exit code $LASTEXITCODE). The lines above say why." }
    if (-not (Test-Path -LiteralPath $exe)) { throw "The build finished, but $exe is missing." }
    # Dated when the build started, so a file saved while it ran still counts as changed next time.
    Set-Content -LiteralPath $stamp -Value 'Claude Deck was last built from its source at the time of this file.' -Encoding ASCII
    (Get-Item -LiteralPath $stamp).LastWriteTime = $started
    Write-Output "Built $exe"
}

# True when a file the program is built from changed after the last build (or none is recorded).
function Test-DeckOutdated {
    if (-not (Test-Path -LiteralPath $stamp)) { return $true }
    $built = (Get-Item -LiteralPath $stamp).LastWriteTimeUtc
    foreach ($source in $sources) {
        $newer = Get-ChildItem -LiteralPath $source -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.LastWriteTimeUtc -gt $built } |
            Select-Object -First 1
        if ($newer) { return $true }
    }
    return $false
}

function Start-Deck {
    if (-not (Test-Path -LiteralPath $exe)) { Build-Deck }
    try {
        Start-Process -FilePath $exe -WorkingDirectory $appDir
    } catch {
        if ($_.Exception.Message -match 'Access is denied') { throw $blockedAdvice }
        throw
    }
}

function New-DeckShortcut {
    param([string]$Path)
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut($Path)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $appDir
    if (Test-Path -LiteralPath $icon) { $lnk.IconLocation = '{0},0' -f $icon }
    $lnk.Description = 'Run and watch Claude Code sessions'
    $lnk.Save()
    Write-Output "Created $Path"
}

function Remove-DeckFile {
    param([string]$Path)
    if (Test-Path -LiteralPath $Path) {
        Remove-Item -LiteralPath $Path -Force
        Write-Output "Removed $Path"
    }
}

function Remove-DeckStartup {
    if (Get-ItemProperty -Path $runKey -Name $runName -ErrorAction SilentlyContinue) {
        Remove-ItemProperty -Path $runKey -Name $runName
        Write-Output "Claude Deck no longer starts when you sign in to Windows."
    }
}

if ($Install) {
    if (-not (Get-DeckDotnet)) {
        Write-Warning 'The .NET 8 SDK, which builds Claude Deck, was not found.'
        Install-DeckPrerequisite -Name 'the .NET 8 SDK' -WingetId 'Microsoft.DotNet.SDK.8' -Url 'https://dotnet.microsoft.com/download' -Note ' Windows may ask for administrator approval.'
        if (-not (Get-DeckDotnet)) {
            throw 'The .NET 8 SDK is still missing. Install it from https://dotnet.microsoft.com/download, open a new PowerShell window, then run this again.'
        }
    }
    Write-Output '.NET SDK found.'
    if (-not (Get-ClaudeCommand)) {
        Write-Warning 'Claude Code was not found.'
        # Claude Code's own installer, the one its docs recommend: unlike the winget package, it keeps Claude Code updated.
        if (Read-DeckYesNo 'Install Claude Code now with its official installer (https://claude.ai/install.ps1)?') {
            & $powershellExe -NoProfile -ExecutionPolicy Bypass -Command '[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; irm https://claude.ai/install.ps1 | iex'
            Update-SessionPath
        }
        if (Get-ClaudeCommand) {
            Write-Output 'Claude Code is installed.'
        } else {
            Write-Warning 'Claude Code is still missing. Install it (https://code.claude.com/docs), or set its path later under Claude Deck Preferences > Claude Code.'
        }
    }
    $claudeCmd = Get-ClaudeCommand
    if ($claudeCmd) { Confirm-ClaudeSignIn -Claude $claudeCmd }
    Build-Deck
    foreach ($p in $shortcutPaths) { New-DeckShortcut -Path $p }
    Start-Deck
    Write-Output 'Claude Deck is installed and running. To keep it on the taskbar, right-click its taskbar button and choose "Pin to taskbar".'
    return
}

if ($Uninstall) {
    foreach ($p in $shortcutPaths) { Remove-DeckFile -Path $p }
    Remove-DeckStartup
    Write-Output "Your Claude Deck data is still in $dataDir, and the built program in $appDir. Delete those folders to remove them too."
    return
}

if ($InstallShortcut) {
    if (-not (Test-Path -LiteralPath $exe)) { Build-Deck }
    foreach ($p in $shortcutPaths) { New-DeckShortcut -Path $p }
    return
}

if ($InstallStartup) {
    if (-not (Test-Path -LiteralPath $exe)) { Build-Deck }
    Set-ItemProperty -Path $runKey -Name $runName -Value ('"{0}"' -f $exe)
    Write-Output "Claude Deck now starts when you sign in to Windows."
    return
}

if ($RemoveStartup) {
    Remove-DeckStartup
    return
}

if ($Update) {
    if ($WaitFor -gt 0) {
        $old = Get-Process -Id $WaitFor -ErrorAction SilentlyContinue
        if ($old) { $old.WaitForExit(60000) | Out-Null }
    }
    Build-Deck
    Start-Deck
    return
}

if ($Build) {
    Build-Deck
    return
}

if ((Test-Path -LiteralPath $exe) -and (Test-DeckOutdated)) {
    if ((Get-RunningDeck).Count -gt 0) {
        Write-Warning 'Claude Deck changed since it was built, but it is running, so it was not built again. Close it and run this again to build and start the new version.'
    } else {
        Write-Output 'Claude Deck changed since it was built. Building it again.'
        Build-Deck
    }
}
Start-Deck
