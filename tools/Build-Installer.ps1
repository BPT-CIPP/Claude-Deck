#Requires -Version 5.1
<#
.SYNOPSIS
    Builds Claude Deck's Windows installer (an MSI) for a release, with two stops where the owner
    signs the files by hand.

.DESCRIPTION
    1. Checks the tools: the .NET SDK (8 or later) and the WiX Toolset package (restored from NuGet).
    2. Builds the program, self-contained for win-x64, into installer\out\program.
    3. SIGNING STOP 1: lists Claude Deck's own binaries in that folder (ClaudeDeck.exe and the
       ClaudeDeck*.dll files; Microsoft's files are not listed). Sign them with your own signing
       script, then press Enter. Each file is then checked with Get-AuthenticodeSignature and the
       build goes on only when every one is Valid and carries a timestamp.
    4. Builds the MSI from that folder into installer\out\msi.
    5. SIGNING STOP 2: the same for the MSI itself.
    6. Prints the MSI's path, its SHA-256 and the `gh release upload` command to run.

    This script signs nothing, holds no credentials, calls no signing tool, and uploads nothing.
    The only network use is NuGet's package restore.

.PARAMETER SkipSigning
    Builds an unsigned test MSI and names it "...-unsigned.msi", so it can't be mistaken for a
    release. Both signing stops are skipped.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1 -SkipSigning
#>
[CmdletBinding()]
param(
    [switch]$SkipSigning
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $root 'src\ClaudeDeck.App\ClaudeDeck.App.csproj'
$installerProject = Join-Path $root 'installer\ClaudeDeck.Installer.wixproj'
$outDir = Join-Path $root 'installer\out'
$programDir = Join-Path $outDir 'program'
$msiDir = Join-Path $outDir 'msi'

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

# package.json's version: the one source of truth for Claude Deck's version.
function Get-DeckVersion {
    $package = Get-Content -LiteralPath (Join-Path $root 'package.json') -Raw | ConvertFrom-Json
    if ($package.version -notmatch '^\d+\.\d+\.\d+$') { throw "package.json's version ('$($package.version)') is not MAJOR.MINOR.PATCH." }
    return $package.version
}

# Claude Deck's own binaries in a folder: ClaudeDeck.exe and the ClaudeDeck*.dll files beside it.
function Get-DeckOwnBinary {
    param([string]$Folder)
    $files = @(Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name -eq 'ClaudeDeck.exe' -or $_.Name -like 'ClaudeDeck*.dll' } | Sort-Object Name)
    if (-not ($files | Where-Object { $_.Name -eq 'ClaudeDeck.exe' })) { throw "ClaudeDeck.exe was not found in $Folder." }
    return @($files | ForEach-Object { $_.FullName })
}

# What Get-AuthenticodeSignature says about each file: signer, status, timestamp, and whether that
# is good enough to ship (Valid, and timestamped so it stays valid after the certificate expires).
function Get-DeckSignatureResult {
    param([string[]]$Path)
    foreach ($file in $Path) {
        $sig = Get-AuthenticodeSignature -LiteralPath $file
        $signer = ''
        if ($sig.SignerCertificate) { $signer = $sig.SignerCertificate.Subject }
        $stamped = [bool]$sig.TimeStamperCertificate
        $problem = ''
        if ($sig.Status -ne 'Valid') {
            $problem = "status is $($sig.Status)"
        } elseif (-not $stamped) {
            $problem = 'signed without a timestamp'
        }
        [pscustomobject]@{
            Path        = $file
            Name        = Split-Path -Leaf $file
            Status      = [string]$sig.Status
            Signer      = $signer
            Timestamped = $stamped
            Ok          = ($problem -eq '')
            Problem     = $problem
        }
    }
}

function Show-DeckSignatureResult {
    param([object[]]$Result)
    foreach ($r in $Result) {
        if ($r.Ok) {
            Write-Output ("  OK      {0}  signed by {1}" -f $r.Name, $r.Signer)
        } else {
            $who = ''
            if ($r.Signer) { $who = "  (signer: $($r.Signer))" }
            Write-Output ("  REFUSED {0}  {1}{2}" -f $r.Name, $r.Problem, $who)
        }
    }
}

# Stops unless every file is validly signed and timestamped.
function Assert-DeckSigned {
    param([string[]]$Path)
    $results = @(Get-DeckSignatureResult -Path $Path)
    Show-DeckSignatureResult -Result $results
    $bad = @($results | Where-Object { -not $_.Ok })
    if ($bad.Count -gt 0) {
        throw "$($bad.Count) of $($results.Count) files are not validly signed and timestamped: $(($bad | ForEach-Object { $_.Name }) -join ', ')."
    }
}

# The owner's turn: lists the files, waits for Enter, then checks them. Q stops the build.
function Wait-DeckSigning {
    param([string]$What, [string[]]$Path)
    Write-Output ''
    Write-Output "SIGN $What NOW. Use your own signing script on these files, then come back here:"
    foreach ($file in $Path) { Write-Output "  $file" }
    while ($true) {
        $answer = Read-Host 'Press Enter when they are signed to check them (or type Q to stop)'
        if ($answer -match '^\s*[qQ]') { throw 'Stopped by request before the files were signed.' }
        $results = @(Get-DeckSignatureResult -Path $Path)
        Show-DeckSignatureResult -Result $results
        if (-not ($results | Where-Object { -not $_.Ok })) { return }
        Write-Warning 'Not every file is validly signed and timestamped yet. Sign the ones marked REFUSED.'
    }
}

function Invoke-DeckInstallerBuild {
    $version = Get-DeckVersion
    Write-Output "Claude Deck $version installer"

    # 1. Tools.
    $dotnet = Get-DeckDotnet
    if (-not $dotnet) {
        throw 'The .NET SDK (version 8 or later) was not found. Get it from https://dotnet.microsoft.com/download, open a new PowerShell window, then run this again.'
    }
    Write-Output 'Checking the WiX Toolset package (restored from NuGet).'
    & $dotnet restore $installerProject --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The WiX Toolset package could not be restored (dotnet restore exit code $LASTEXITCODE). The lines above say why; NuGet (nuget.org) must be reachable." }

    # 2. The program, self-contained so the PC needs no .NET. A build into a folder (not a publish)
    # is what carries the window's compiled XAML. The output folder ends in a separator: the build
    # joins some file names straight onto it.
    if (Test-Path -LiteralPath $programDir) { Remove-Item -LiteralPath $programDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $programDir, $msiDir | Out-Null
    Write-Output 'Building the program (self-contained, win-x64, Release).'
    & $dotnet build $appProject -c Release -r win-x64 --self-contained true -o ($programDir + '/') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The program did not build (dotnet build exit code $LASTEXITCODE). The lines above say why." }
    $own = Get-DeckOwnBinary -Folder $programDir

    # 3. Signing stop 1: Claude Deck's own binaries.
    $name = "ClaudeDeck-$version-x64"
    if ($SkipSigning) {
        $name = "$name-unsigned"
        Write-Warning 'SkipSigning: this build is for testing only. Neither the program nor the MSI is signed.'
    } else {
        Wait-DeckSigning -What "CLAUDE DECK'S OWN FILES ($($own.Count))" -Path $own
        Write-Output 'All of Claude Deck''s own files are validly signed and timestamped.'
    }

    # 4. The MSI, from the (now signed) program folder. An MSI of this name from an earlier run goes first.
    Write-Output 'Building the MSI.'
    $stale = Join-Path $msiDir "$name.msi"
    if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Force }
    # Intermediate files of an earlier run go too: the files signed since then have to be read again.
    foreach ($leftover in @((Join-Path $root 'installer\obj'), (Join-Path $root 'installer\bin'))) {
        if (Test-Path -LiteralPath $leftover) { Remove-Item -LiteralPath $leftover -Recurse -Force }
    }
    $buildStarted = Get-Date
    & $dotnet build $installerProject -c Release "-p:DeckPublishDir=$programDir" "-p:OutputName=$name" -o ($msiDir + '/') --nologo
    if ($LASTEXITCODE -ne 0) { throw "The MSI did not build (dotnet build exit code $LASTEXITCODE). The lines above say why." }
    $msi = Join-Path $msiDir "$name.msi"
    if (-not (Test-Path -LiteralPath $msi)) { throw "The build finished, but $msi is missing." }
    # A build that finds nothing to do leaves an older file in place: this one must be from now.
    if ((Get-Item -LiteralPath $msi).LastWriteTime -lt $buildStarted) { throw "$msi is older than this run, so it was not rebuilt." }

    # 5. Signing stop 2: the MSI.
    if (-not $SkipSigning) {
        Wait-DeckSigning -What 'THE MSI' -Path @($msi)
        Write-Output 'The MSI is validly signed and timestamped.'
    }

    # 6. What to do with it.
    $hash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash
    Write-Output ''
    Write-Output "File:    $msi"
    Write-Output "SHA-256: $hash"
    if ($SkipSigning) {
        Write-Warning 'This is an unsigned test build. Do not upload it to a release.'
    } else {
        Write-Output 'Once the release for this version exists on GitHub, upload the MSI with:'
        Write-Output "gh release upload v$version `"$msi`""
    }
}

# Dot-sourcing this file (to test the signature checks) loads the functions and builds nothing.
if ($MyInvocation.InvocationName -ne '.') {
    Invoke-DeckInstallerBuild
}
