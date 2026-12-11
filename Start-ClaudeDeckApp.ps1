#Requires -Version 5.1
<#
.SYNOPSIS
    Takes a PC from nothing to a running Claude Deck, and builds, starts, updates and removes it.

.DESCRIPTION
    Claude Deck is a Windows program built from its own source folder: ClaudeDeck.exe, in the "app"
    folder beside this script. This one script does everything:

      - On a PC with no copy of Claude Deck, run just this file (downloaded on its own). It asks
        where to put Claude Deck, downloads it there with Git, and runs the installer from that copy.
      - In a copy of Claude Deck that has never been built, run it with no switches: it does the
        full first-time setup, the same as -Install.
      - In a copy that is built, run it with no switches: it builds again if the source changed
        since the last build (unless Claude Deck is running), then starts it. Starting it again
        while it runs shows the window that is already open.

    -Install checks for what Claude Deck needs (Git, the .NET 8 SDK that builds it, the Microsoft
    Edge WebView2 Runtime that draws the terminal pane, and Claude Code signed in to your Claude
    plan) and offers to install what is missing. Nothing is installed or downloaded without a Yes
    (or the -Yes switch).

    WHERE THE FOLDER HAS TO BE. Many managed PCs run a Microsoft Defender attack surface
    reduction rule that blocks programs Windows has not seen before, and a program built on your
    own PC is always one of those. Keep the Claude Deck folder under a location your organization's
    Defender policy excludes from that rule, and Claude Deck is built and runs there. If Windows
    answers "Access is denied" when the program starts, the folder is outside such a location: move
    or clone it into one and run -Install again. Ask whoever manages Defender on your PC which
    folders those are.

.PARAMETER Install
    Sets Claude Deck up for the current user: checks for Git, the .NET 8 SDK, the WebView2 Runtime
    and Claude Code and offers to install a missing one (winget for the first three, Claude Code's
    official installer for the last), signs Claude Code in if needed, clears what the retired
    browser version left behind, builds Claude Deck, creates the "Claude Deck" shortcuts, and
    starts it.

.PARAMETER Uninstall
    Removes the shortcuts and the start-with-Windows entry, and anything the retired browser
    version left behind. Keeps your data folder (%LOCALAPPDATA%\ClaudeDeck), the built program,
    and Claude Code's own files.

.PARAMETER Build
    Builds Claude Deck again from this folder's source. Close Claude Deck first.

.PARAMETER Update
    Builds Claude Deck again after its source was updated, then starts it. This is what
    "Update and restart" in Claude Deck runs. With -WaitFor, it first waits for that process
    (the Claude Deck being replaced) to end. It never asks a question. A failure is shown in the
    window (which stays open until you press Enter when someone can) and written to
    %LOCALAPPDATA%\ClaudeDeck\update-error.log.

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

.PARAMETER Yes
    Answers Yes to every question about installing or downloading something, for setup that runs
    without anyone at the keyboard. A Claude Code that is not signed in is not signed in for you
    (that needs a browser): the script prints the command to run later. winget may still show a
    Windows administrator prompt (UAC) for machine-wide installs such as Git, the .NET SDK and the
    WebView2 Runtime. A script run alone with -Yes needs -InstallTo as well.

.PARAMETER InstallTo
    For a script that has no Claude Deck source beside it: the folder to download Claude Deck into,
    so the script does not ask for one. Ignored, with a warning, when the source is beside the
    script.

.EXAMPLE
    .\Start-ClaudeDeckApp.ps1

.EXAMPLE
    .\Start-ClaudeDeckApp.ps1 -Install

.EXAMPLE
    .\Start-ClaudeDeckApp.ps1 -Yes -InstallTo C:\Tools\Claude-Deck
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
    [switch]$RemoveStartup,
    [switch]$Yes,
    [string]$InstallTo
)

$ErrorActionPreference = 'Stop'
$repoUrl = 'https://github.com/BPT-CIPP/Claude-Deck.git'
$scriptPath = $MyInvocation.MyCommand.Path
if ($scriptPath) { $root = Split-Path -Parent $scriptPath } else { $root = (Get-Location).Path }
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
# What the retired browser version left behind. The app's own shortcuts are named "Claude Deck"
# and stay, so only the browser version's names are listed here.
$browserShortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Start Claude Deck.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Start Claude Deck.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Startup')) 'Claude Deck.lnk')
)
$browserTaskName = 'Claude Deck'
$claudeNativeExe = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
$defenderAdvice = 'Many managed PCs run a Microsoft Defender rule that blocks programs Windows has not seen before, and a program built on your own PC is always one of them. Choose a folder under a location your organization''s Defender policy excludes from that rule. Ask whoever manages Defender on your PC which folders those are.'
$blockedAdvice = 'Windows refused to start the program Claude Deck just built ("Access is denied"). On a managed PC that is Microsoft Defender blocking a program it has not seen before. Keep this folder under a location your organization''s Defender policy excludes from that rule, then run this script with -Install again. Ask whoever manages Defender on your PC which folders those are.'
$wingetAdvice = 'winget is not available on this PC. It comes with "App Installer": get it from the Microsoft Store (search for App Installer) or https://aka.ms/getwinget, then run this again to have the rest installed for you.'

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

# Asks a yes/no question, defaulting to no, since yes installs or downloads software. With -Yes the
# answer is yes. Where nobody can answer (-NonInteractive), the answer is no.
function Read-DeckYesNo {
    param([string]$Question)
    if ($Yes) {
        Write-Host "$Question Yes (-Yes)."
        return $true
    }
    $choices = [System.Management.Automation.Host.ChoiceDescription[]]@('&Yes', '&No')
    try {
        return ($Host.UI.PromptForChoice('', $Question, $choices, 1) -eq 0)
    } catch [System.Management.Automation.MethodInvocationException] {
        return $false
    }
}

# Runs a native command and returns its output lines and exit code. Under ErrorActionPreference
# 'Stop', Windows PowerShell 5.1 throws as soon as a native command writes to stderr when that
# stream is redirected (2>$null, 2>&1, *> $null), so the preference is 'Continue' while it runs.
# With -Show the output goes to the window as it is written and only the exit code comes back.
function Invoke-DeckNative {
    param([string]$FilePath, [string[]]$Arguments = @(), [switch]$Show)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($Show) {
            & $FilePath @Arguments | Out-Host
            $lines = @()
        } else {
            $lines = @(& $FilePath @Arguments 2>&1 | ForEach-Object { "$_" })
        }
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    return [pscustomobject]@{ Output = @($lines); ExitCode = $code }
}

# True when this PowerShell was started with -NonInteractive (or an abbreviation of it).
function Test-DeckNonInteractive {
    foreach ($a in [Environment]::GetCommandLineArgs()) {
        if ($a -match '^[-/]noni') { return $true }
    }
    return $false
}

# Keeps the window open until Enter is pressed, when someone can press it: not with
# -NonInteractive and not when input is redirected.
function Wait-DeckEnter {
    if ((Test-DeckNonInteractive) -or [Console]::IsInputRedirected) { return }
    try { Read-Host 'Press Enter to close this window' | Out-Null } catch { return }
}

# Says once per run how to get winget.
function Write-DeckWingetNotice {
    if ($script:wingetNoticeShown) { return }
    $script:wingetNoticeShown = $true
    Write-Warning $wingetAdvice
}

# True when the folder holding this script also holds Claude Deck's source. A script that was
# downloaded on its own, or has no file at all, has none.
function Test-DeckSource {
    param([string]$ScriptPath)
    if (-not $ScriptPath) { return $false }
    $dir = Split-Path -Parent $ScriptPath
    if (-not $dir) { $dir = '.' }
    return (Test-Path -LiteralPath (Join-Path $dir 'src\ClaudeDeck.App\ClaudeDeck.App.csproj'))
}

# winget's path, or nothing when this PC has no winget.
function Get-DeckWinget {
    $cmd = Get-Command winget.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    return $null
}

# Git's path, or nothing.
function Get-DeckGit {
    $cmd = Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    return $null
}

# The dotnet that can build Claude Deck: one with an SDK of version 8 or later.
function Get-DeckDotnet {
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if (-not $cmd) { return $null }
    foreach ($line in (Invoke-DeckNative -FilePath $cmd.Source -Arguments @('--list-sdks')).Output) {
        if ($line -match '^(\d+)\.') {
            if ([int]$Matches[1] -ge 8) { return $cmd.Source }
        }
    }
    return $null
}

# The version of the Evergreen WebView2 Runtime, or nothing when it is not installed. Microsoft's
# documented check: the "pv" value under the EdgeUpdate Clients key for the runtime's id, in HKLM
# (the WOW6432Node view on 64-bit Windows; per-machine installs) or HKCU (per-user installs). A
# version of 0.0.0.0, an empty value or no value means not installed.
function Get-DeckWebView2Version {
    $guid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    $keys = @()
    if ([Environment]::Is64BitOperatingSystem) {
        $keys += "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$guid"
    } else {
        $keys += "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$guid"
    }
    $keys += "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$guid"
    foreach ($key in $keys) {
        $pv = (Get-ItemProperty -LiteralPath $key -Name pv -ErrorAction SilentlyContinue).pv
        $version = $null
        if ($pv -and [version]::TryParse([string]$pv, [ref]$version) -and $version -gt [version]'0.0.0.0') { return [string]$pv }
    }
    return $null
}

function Get-ClaudeCommand {
    if (Test-Path -LiteralPath $claudeNativeExe) { return $claudeNativeExe }
    $cmd = Get-Command claude -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    return $null
}

# Offers to install a missing prerequisite with winget. The caller checks for it again afterwards.
function Install-DeckPrerequisite {
    param([string]$Name, [string]$WingetId, [string]$Url, [string]$Note)
    $winget = Get-DeckWinget
    if (-not $winget) {
        Write-Warning "Without winget, $Name can't be installed for you. Get it from $Url."
        return
    }
    if (-not (Read-DeckYesNo "Install $Name now with winget?$Note")) {
        Write-Warning "Skipped installing $Name. Get it from $Url."
        return
    }
    $wingetArgs = @('install', '--id', $WingetId, '--exact', '--source', 'winget', '--accept-source-agreements', '--accept-package-agreements')
    $proc = Start-Process -FilePath $winget -ArgumentList $wingetArgs -NoNewWindow -Wait -PassThru
    if ($proc.ExitCode -ne 0) { Write-Warning "winget couldn't install $Name (exit code $($proc.ExitCode))." }
    Update-SessionPath
}

# Signs Claude Code in to the Claude plan if it isn't, so sessions can start. "claude auth status"
# exits 0 when signed in and 1 when not (Claude Code 2.1.296); it makes no model request. A version
# without the auth command is left alone: there, "claude auth status" would be taken as a prompt.
function Confirm-ClaudeSignIn {
    param([string]$Claude)
    $help = (Invoke-DeckNative -FilePath $Claude -Arguments @('--help')).Output -join "`n"
    if ($help -notmatch '(?m)^\s+auth\s') { return }
    $status = Invoke-DeckNative -FilePath $Claude -Arguments @('auth', 'status')
    if ($status.ExitCode -ne 0) {
        if ($Yes) {
            # The sign-in waits for someone at a browser, which setup without anyone at the keyboard cannot give.
            Write-Warning 'Claude Code is not signed in yet. -Yes skips the sign-in, which needs a browser. Before you start a session, open a terminal and run: claude auth login'
            return
        }
        Write-Output 'Claude Code needs to be signed in to your Claude plan before Claude Deck can start a session. Starting the sign-in: finish it in the browser window that opens.'
        Invoke-DeckNative -FilePath $Claude -Arguments @('auth', 'login', '--claudeai') -Show | Out-Null
        $status = Invoke-DeckNative -FilePath $Claude -Arguments @('auth', 'status')
    }
    if ($status.ExitCode -eq 0) {
        Write-Output 'Claude Code is signed in.'
    } else {
        Write-Warning 'Claude Code is not signed in yet. Before you start a session, open a terminal and run: claude auth login'
    }
}

# Checks what Claude Deck needs, one item at a time, and offers to install what is missing:
#   Git       downloads and updates Claude Deck (winget id Git.Git)
#   Sdk       the .NET 8 SDK, which builds it (Microsoft.DotNet.SDK.8); required, so this throws if it stays missing
#   WebView2  the Microsoft Edge WebView2 Runtime, which draws the terminal pane (Microsoft.EdgeWebView2Runtime)
#   Claude    Claude Code (its official installer), signed in to your Claude plan
# Every offer is a yes/no question, answered Yes by -Yes. Git, WebView2 and Claude Code that stay
# missing are reported and setup goes on.
function Confirm-DeckPrerequisites {
    param([ValidateSet('Git', 'Sdk', 'WebView2', 'Claude')][string[]]$Need = @('Git', 'Sdk', 'WebView2', 'Claude'))
    $missing = @()
    if (($Need -contains 'Git') -and -not (Get-DeckGit)) { $missing += 'Git' }
    if (($Need -contains 'Sdk') -and -not (Get-DeckDotnet)) { $missing += 'Sdk' }
    if (($Need -contains 'WebView2') -and -not (Get-DeckWebView2Version)) { $missing += 'WebView2' }
    if (($missing.Count -gt 0) -and -not (Get-DeckWinget)) { Write-DeckWingetNotice }

    if ($Need -contains 'Git') {
        if ($missing -contains 'Git') {
            Write-Warning 'Git was not found. Claude Deck needs it to check for and apply updates.'
            Install-DeckPrerequisite -Name 'Git' -WingetId 'Git.Git' -Url 'https://git-scm.com/download/win' -Note ' Windows may ask for administrator approval.'
            if (Get-DeckGit) {
                Write-Output 'Git is installed.'
            } else {
                Write-Warning 'Git is still missing. Claude Deck runs without it, but cannot update itself until Git is installed.'
            }
        } else {
            Write-Output 'Git found.'
        }
    }

    if ($Need -contains 'Sdk') {
        if ($missing -contains 'Sdk') {
            Write-Warning 'The .NET 8 SDK, which builds Claude Deck, was not found.'
            Install-DeckPrerequisite -Name 'the .NET 8 SDK' -WingetId 'Microsoft.DotNet.SDK.8' -Url 'https://dotnet.microsoft.com/download' -Note ' Windows may ask for administrator approval.'
            if (-not (Get-DeckDotnet)) {
                throw 'The .NET 8 SDK is still missing. Install it from https://dotnet.microsoft.com/download, open a new PowerShell window, then run this again.'
            }
        }
        Write-Output '.NET SDK found.'
    }

    if ($Need -contains 'WebView2') {
        if ($missing -contains 'WebView2') {
            Write-Warning 'The Microsoft Edge WebView2 Runtime, which draws the terminal pane, was not found. It is part of Windows 11.'
            Install-DeckPrerequisite -Name 'the Microsoft Edge WebView2 Runtime' -WingetId 'Microsoft.EdgeWebView2Runtime' -Url 'https://developer.microsoft.com/microsoft-edge/webview2#download-the-webview2-runtime' -Note ' Windows may ask for administrator approval.'
            if (Get-DeckWebView2Version) {
                Write-Output 'The WebView2 Runtime is installed.'
            } else {
                Write-Warning 'The WebView2 Runtime is still missing. Claude Deck cannot draw its terminal pane until it is installed.'
            }
        } else {
            Write-Output 'WebView2 Runtime found.'
        }
    }

    if ($Need -contains 'Claude') {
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
    }
}

# Why a folder can't hold Claude Deck, or nothing when it can: it must not be under the Windows
# folder or Program Files.
function Get-DeckFolderProblem {
    param([string]$Folder)
    $full = $Folder.TrimEnd('\') + '\'
    foreach ($protected in @($env:SystemRoot, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramW6432)) {
        if (-not $protected) { continue }
        $prefix = $protected.TrimEnd('\') + '\'
        if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return "$Folder is under $protected, which Windows protects. Choose a folder in your user profile or another location you own (-InstallTo)."
        }
    }
    return $null
}

# True when the folder, or the nearest folder above it that exists, is inside a git working tree.
function Test-DeckInGitTree {
    param([string]$Folder, [string]$Git)
    $dir = $Folder
    while ($dir -and -not (Test-Path -LiteralPath $dir)) { $dir = Split-Path -Parent $dir }
    if (-not $dir) { return $false }
    $r = Invoke-DeckNative -FilePath $Git -Arguments @('-C', $dir, 'rev-parse', '--is-inside-work-tree')
    return (($r.ExitCode -eq 0) -and (($r.Output -join ' ') -match 'true'))
}

# For a script that has no Claude Deck source beside it: makes sure Git is present, settles the
# folder, downloads Claude Deck there with git clone, and returns the folder. A folder that already
# holds Claude Deck is used as it is. Nothing is downloaded without a Yes (or -Yes). Messages go
# through Write-Host because the folder is this function's output.
function Install-DeckSource {
    param([string]$Folder, [string]$RepoUrl)
    if ((-not $Folder) -and $Yes) {
        throw 'With -Yes there is no one to ask which folder to use. Add -InstallTo <folder>, for example -InstallTo "$env:USERPROFILE\Claude-Deck" (a folder your organization''s Defender policy allows programs to be built in).'
    }
    $git = Get-DeckGit
    if (-not $git) {
        Write-Warning 'Git was not found. Claude Deck is downloaded with it.'
        if (-not (Get-DeckWinget)) { Write-DeckWingetNotice }
        Install-DeckPrerequisite -Name 'Git' -WingetId 'Git.Git' -Url 'https://git-scm.com/download/win' -Note ' Windows may ask for administrator approval.'
        $git = Get-DeckGit
        if (-not $git) {
            throw 'Git is still missing. Install it from https://git-scm.com/download/win, open a new PowerShell window, then run this again.'
        }
    }
    Write-Host $defenderAdvice
    if (-not $Folder) {
        $default = Join-Path $env:USERPROFILE 'Claude-Deck'
        $answer = ''
        try { $answer = Read-Host "Folder to put Claude Deck in (press Enter for $default)" } catch { $answer = '' }
        if ($answer) { $Folder = $answer.Trim().Trim('"') } else { $Folder = $default }
    }
    $Folder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Folder)
    $problem = Get-DeckFolderProblem -Folder $Folder
    if ($problem) { throw $problem }
    $launcher = Join-Path $Folder 'Start-ClaudeDeckApp.ps1'
    if ((Test-Path -LiteralPath $launcher) -and (Test-Path -LiteralPath (Join-Path $Folder 'src\ClaudeDeck.App\ClaudeDeck.App.csproj'))) {
        Write-Host "Using the Claude Deck copy that is already in $Folder."
        return $Folder
    }
    if (Test-DeckInGitTree -Folder $Folder -Git $git) {
        throw "$Folder is inside another git working tree. Choose a folder outside it (-InstallTo), so Claude Deck's own repository stays separate."
    }
    if ((Test-Path -LiteralPath $Folder) -and (@(Get-ChildItem -LiteralPath $Folder -Force).Count -gt 0)) {
        throw "$Folder already exists and does not hold Claude Deck. Choose another folder (-InstallTo), or empty this one."
    }
    if (-not (Read-DeckYesNo "Download Claude Deck from $RepoUrl into $Folder now?")) {
        throw 'Claude Deck was not downloaded. Run this again and answer Yes, or add -Yes.'
    }
    Write-Host "Downloading Claude Deck into $Folder."
    $clone = Invoke-DeckNative -FilePath $git -Arguments @('clone', '--quiet', '--', $RepoUrl, $Folder) -Show
    if ($clone.ExitCode -ne 0) {
        throw "git clone did not finish (exit code $($clone.ExitCode)). The lines above say why. Check the network connection and the folder, then run this again."
    }
    if (-not (Test-Path -LiteralPath $launcher)) {
        throw "The download finished, but $launcher is missing. Delete $Folder and run this again."
    }
    return $Folder
}

# The Claude Deck processes running from this folder's build.
function Get-RunningDeck {
    return @(Get-Process -Name ClaudeDeck -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
}

# Builds the program into the "app" folder. The files of a running Claude Deck are in use, so it
# has to be closed first. With -Offer, a missing .NET SDK is offered for install; without it (the
# update that runs unattended) the build stops with a message instead.
function Build-Deck {
    param([switch]$Offer)
    $dotnet = Get-DeckDotnet
    if ((-not $dotnet) -and $Offer) {
        Confirm-DeckPrerequisites -Need 'Sdk'
        $dotnet = Get-DeckDotnet
    }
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
    if (-not (Test-Path -LiteralPath $exe)) { Build-Deck -Offer }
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

# Clears what the retired browser version of Claude Deck left behind: a server that may still be
# running (both versions keep the same session list, so only one may run), its "Start Claude Deck"
# shortcuts and the older Startup-folder shortcut, and its "Claude Deck" sign-in task. A PC that
# never ran it has nothing here, and this prints nothing.
function Remove-DeckBrowserVersion {
    param(
        [string]$DataDir = $dataDir,
        [string[]]$ShortcutPaths = $browserShortcuts,
        [string]$TaskName = $browserTaskName
    )
    # Each step stands alone: one that fails cannot stop the others, or the install or uninstall
    # that called this.

    # A browser-version server records its port and process in runtime.json and its access token
    # in secret.json. Ask it to stop, as its own -Uninstall did, when that process is a node
    # process. A runtime.json whose process has ended, or belongs to another program, is stale:
    # it is deleted so later runs find nothing.
    try {
        $runtime = Join-Path $DataDir 'runtime.json'
        $secret = Join-Path $DataDir 'secret.json'
        if (Test-Path -LiteralPath $runtime) {
            $rt = $null
            try { $rt = Get-Content -LiteralPath $runtime -Raw | ConvertFrom-Json } catch { $rt = $null }
            $serverPid = 0
            $serverPort = 0
            if ($rt -and [int]::TryParse([string]$rt.pid, [ref]$serverPid) -and [int]::TryParse([string]$rt.port, [ref]$serverPort) -and ($serverPid -gt 0)) {
                $proc = $null
                if ($serverPid -ne $PID) { $proc = Get-Process -Id $serverPid -ErrorAction SilentlyContinue }
                if ($proc -and ($proc.ProcessName -eq 'node')) {
                    if (Test-Path -LiteralPath $secret) {
                        try {
                            $token = (Get-Content -LiteralPath $secret -Raw | ConvertFrom-Json).token
                            Invoke-RestMethod -Method Post -Uri ('http://127.0.0.1:{0}/api/shutdown' -f $serverPort) -Headers @{ 'x-deck-token' = $token } -TimeoutSec 10 | Out-Null
                            Write-Output 'Stopped the browser version of Claude Deck.'
                        } catch {
                            Write-Warning "Could not stop the browser version of Claude Deck: $($_.Exception.Message) If its window is still open, close it before using the app."
                        }
                    }
                } else {
                    Remove-Item -LiteralPath $runtime -Force
                }
            }
        }
    } catch {
        Write-Warning "Could not check for a running browser version of Claude Deck: $($_.Exception.Message)"
    }

    foreach ($p in $ShortcutPaths) {
        try { Remove-DeckFile -Path $p } catch { Write-Warning "Could not remove ${p}: $($_.Exception.Message)" }
    }

    # Its sign-in task runs Start-ClaudeDeck.ps1; a task of the same name that does not is left alone.
    try {
        $task = Get-ScheduledTask -TaskName $TaskName -TaskPath '\' -ErrorAction SilentlyContinue
        if ($task -and (Test-DeckBrowserTask -Task $task)) {
            try {
                Unregister-ScheduledTask -TaskName $TaskName -TaskPath '\' -Confirm:$false
                Write-Output "Removed the '$TaskName' sign-in task."
            } catch {
                Write-Warning "Could not remove the '$TaskName' sign-in task: $($_.Exception.Message) Remove it in Task Scheduler."
            }
        }
    } catch {
        Write-Verbose "Scheduled tasks could not be read: $($_.Exception.Message)"
    }
}

# True when one of a scheduled task's actions has Start-ClaudeDeck.ps1 (the browser version's
# script) in its arguments.
function Test-DeckBrowserTask {
    param($Task)
    foreach ($action in @($Task.Actions)) {
        if ("$($action.Arguments)" -match 'Start-ClaudeDeck\.ps1') { return $true }
    }
    return $false
}

# The "Claude Deck" shortcuts that start some other copy of the program: each one that exists and
# whose target is not this copy's ClaudeDeck.exe (as New-DeckShortcut writes it). An unreadable
# shortcut counts as another copy's.
function Get-DeckForeignShortcut {
    param([string[]]$Paths = $shortcutPaths, [string]$Target = $exe)
    $found = @()
    foreach ($p in $Paths) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        $linked = ''
        try { $linked = (New-Object -ComObject WScript.Shell).CreateShortcut($p).TargetPath } catch { $linked = '' }
        if (-not [string]::Equals([string]$linked, $Target, [System.StringComparison]::OrdinalIgnoreCase)) { $found += $p }
    }
    return $found
}

# For -Update: shows a failure in the window, writes it to update-error.log in the data folder,
# and keeps the window open until Enter when someone can press it.
function Write-DeckUpdateFailure {
    param([string]$Message, [string]$LogDir = $dataDir)
    Write-Host "Claude Deck did not update: $Message" -ForegroundColor Red
    try {
        if (-not (Test-Path -LiteralPath $LogDir)) { New-Item -ItemType Directory -Path $LogDir -Force | Out-Null }
        $logFile = Join-Path $LogDir 'update-error.log'
        Add-Content -LiteralPath $logFile -Value ('{0}  {1}' -f (Get-Date -Format 's'), $Message)
        Write-Host "This is also in $logFile"
    } catch {
        Write-Host "The log file could not be written: $($_.Exception.Message)"
    }
    Wait-DeckEnter
}

# The whole first-time setup: prerequisites, clean-up of the browser version, build, shortcuts, start.
function Install-Deck {
    Confirm-DeckPrerequisites
    Remove-DeckBrowserVersion
    Build-Deck
    foreach ($p in $shortcutPaths) { New-DeckShortcut -Path $p }
    Start-Deck
    Write-Output 'Claude Deck is installed and running. To keep it on the taskbar, right-click its taskbar button and choose "Pin to taskbar".'
}

# No Claude Deck source beside this script (it was downloaded on its own): download Claude Deck,
# then run the installer from that copy in this window.
if (-not (Test-DeckSource -ScriptPath $scriptPath)) {
    if ($Build -or $Update -or $Uninstall -or $InstallShortcut -or $InstallStartup -or $RemoveStartup) {
        throw 'There is no Claude Deck source beside this script, so there is nothing to build, update or remove. Run the script from inside a Claude Deck folder, or run it with no switches to download and install Claude Deck.'
    }
    Write-Output 'There is no Claude Deck source beside this script. Setting Claude Deck up from scratch.'
    $folder = Install-DeckSource -Folder $InstallTo -RepoUrl $repoUrl
    $installer = Join-Path $folder 'Start-ClaudeDeckApp.ps1'
    $installerArgs = @('-NoProfile')
    if (Test-DeckNonInteractive) { $installerArgs += '-NonInteractive' }
    $installerArgs += @('-ExecutionPolicy', 'Bypass', '-File', $installer, '-Install')
    if ($Yes) { $installerArgs += '-Yes' }
    Write-Output "Running the installer from $folder."
    $run = Invoke-DeckNative -FilePath $powershellExe -Arguments $installerArgs -Show
    if ($run.ExitCode -ne 0) { throw "The installer did not finish (exit code $($run.ExitCode)). The lines above say why." }
    return
}

if ($InstallTo) {
    Write-Warning "-InstallTo is for a script that has no Claude Deck source beside it. This script has its source in $root, so -InstallTo is ignored."
}

if ($Install) {
    Install-Deck
    return
}

if ($Uninstall) {
    foreach ($p in $shortcutPaths) { Remove-DeckFile -Path $p }
    Remove-DeckStartup
    Remove-DeckBrowserVersion
    Write-Output "Your Claude Deck data is still in $dataDir, and the built program in $appDir. Delete those folders to remove them too."
    return
}

if ($InstallShortcut) {
    if (-not (Test-Path -LiteralPath $exe)) { Build-Deck -Offer }
    foreach ($p in $shortcutPaths) { New-DeckShortcut -Path $p }
    return
}

if ($InstallStartup) {
    if (-not (Test-Path -LiteralPath $exe)) { Build-Deck -Offer }
    Set-ItemProperty -Path $runKey -Name $runName -Value ('"{0}"' -f $exe)
    Write-Output "Claude Deck now starts when you sign in to Windows."
    return
}

if ($RemoveStartup) {
    Remove-DeckStartup
    return
}

if ($Update) {
    try {
        if ($WaitFor -gt 0) {
            $old = Get-Process -Id $WaitFor -ErrorAction SilentlyContinue
            if ($old) { $old.WaitForExit(60000) | Out-Null }
        }
        Build-Deck
        Start-Deck
    } catch {
        Write-DeckUpdateFailure -Message $_.Exception.Message
        exit 1
    }
    # After the restart, and in its own try so it can never hold the restart up or break it: the
    # same clean-up -Install does, for a PC that updated from the browser version.
    try { Remove-DeckBrowserVersion } catch { Write-Verbose "Browser-version clean-up: $($_.Exception.Message)" }
    return
}

if ($Build) {
    Build-Deck -Offer
    return
}

# No switches. A program that has never been built gets the full first-time setup, unless a
# "Claude Deck" shortcut already starts another copy: that shortcut is the PC's Claude Deck, and
# only -Install repoints it. Then this copy is built and started, and the shortcuts stay as they are.
if (-not (Test-Path -LiteralPath $exe)) {
    $foreign = @(Get-DeckForeignShortcut)
    if ($foreign.Count -eq 0) {
        Write-Output 'Claude Deck has not been built on this PC yet. Setting it up first.'
        Install-Deck
        return
    }
    Write-Output 'This copy of Claude Deck has not been built yet. Building it.'
    Build-Deck -Offer
    Start-Deck
    Write-Output "Your Claude Deck shortcut ($($foreign[0])) starts a different copy. Run this script with -Install to make this copy the one the shortcuts start."
    return
}

if (Test-DeckOutdated) {
    if ((Get-RunningDeck).Count -gt 0) {
        Write-Warning 'Claude Deck changed since it was built, but it is running, so it was not built again. Close it and run this again to build and start the new version.'
    } else {
        Write-Output 'Claude Deck changed since it was built. Building it again.'
        Build-Deck -Offer
    }
}
Start-Deck
