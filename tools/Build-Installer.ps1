#Requires -Version 5.1
<#
.SYNOPSIS
    Builds Claude Deck's Windows installer (an MSI) for a release, with two stops where the owner
    signs the files by hand.

.DESCRIPTION
    1. Checks that a signed build is of the released commit: HEAD is exactly the tag v<version>
       (package.json's version) and the working tree is clean.
    2. Checks the tools: the .NET SDK (8 or later) and the WiX Toolset package (restored from NuGet).
    3. Builds the program, self-contained for win-x64, into installer\out\program.
    4. SIGNING STOP 1: lists Claude Deck's own binaries in that folder (ClaudeDeck.exe and the
       ClaudeDeck*.dll files). Sign them with your own signing script, then press Enter. Every .exe
       and .dll in the folder is then checked with Get-AuthenticodeSignature: each must be Valid
       and carry a timestamp (Microsoft's files arrive signed). With -Thumbprint, Claude Deck's own
       files must also be signed by that certificate.
    5. Takes a SHA-256 snapshot of the program folder, builds the MSI under a holding name
       (ClaudeDeck-X.Y.Z-x64-pending.msi) and stops if any file in the folder changed meanwhile.
    6. SIGNING STOP 2: the same for the MSI (sign the pending file). Only when it passes is the file
       renamed to ClaudeDeck-X.Y.Z-x64.msi; the holding file never survives the run.
    7. Prints the MSI's path, its SHA-256 and the `gh release upload` command to run.

    This script signs nothing, holds no credentials, calls no signing tool, and uploads nothing.
    The only network use is NuGet's package restore.

.PARAMETER SkipSigning
    Builds an unsigned test MSI and names it "...-unsigned.msi", so it can't be mistaken for a
    release. Both signing stops and the tag check are skipped.

.PARAMETER AllowUntagged
    Builds from a commit that is not the tagged release (or from a dirty tree) for testing, still
    with both signing stops. The MSI is named "...-untagged.msi", a name the update check never
    offers. Not needed with -SkipSigning.

.PARAMETER Thumbprint
    The thumbprint (40 hex digits) of the certificate that signs Claude Deck's own binaries and the
    MSI. When given, a file signed by any other certificate is refused.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1 -Thumbprint 0123456789ABCDEF0123456789ABCDEF01234567

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Build-Installer.ps1 -SkipSigning
#>
[CmdletBinding()]
param(
    [switch]$SkipSigning,
    [switch]$AllowUntagged,
    [string]$Thumbprint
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

# Runs git in a repository. Windows PowerShell 5.1 throws when a native command writes to stderr
# and its stderr is redirected while ErrorActionPreference is Stop, so it is Continue in here.
function Invoke-DeckGit {
    param([string]$Repo, [string[]]$Arguments)
    if (-not (Get-Command git.exe -ErrorAction SilentlyContinue)) { throw 'git was not found. Install Git, open a new PowerShell window, then run this again.' }
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & git.exe -C $Repo @Arguments 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $saved
    }
    [pscustomobject]@{ ExitCode = $code; Output = @($output | ForEach-Object { "$_" }) }
}

# What is wrong with building a release from this checkout: HEAD must be exactly the tag
# v<version> and nothing may be changed or untracked. Returns the problems (none: fine).
function Get-DeckSourceProblem {
    param([string]$Repo, [string]$Version)
    $problems = New-Object System.Collections.Generic.List[string]
    $tag = Invoke-DeckGit -Repo $Repo -Arguments @('describe', '--exact-match', '--tags', 'HEAD')
    $tagText = ($tag.Output -join ' ').Trim()
    if ($tag.ExitCode -ne 0) {
        $problems.Add("HEAD is not at a tag. A release is built from exactly the tag v$Version (git describe: $tagText).")
    } elseif ($tagText -ne "v$Version") {
        $problems.Add("HEAD is at the tag '$tagText', and package.json says $Version, so a release is built from exactly the tag v$Version.")
    }
    $status = Invoke-DeckGit -Repo $Repo -Arguments @('status', '--porcelain')
    if ($status.ExitCode -ne 0) {
        $problems.Add("git status failed: $(($status.Output -join ' ').Trim())")
    } elseif ($status.Output.Count -gt 0) {
        $problems.Add("The working tree is not clean ($($status.Output.Count) changed or untracked paths). A release is built from a clean checkout of the tag.")
    }
    return $problems.ToArray()
}

# A certificate thumbprint as 40 uppercase hex digits (spaces and the invisible mark Windows adds when
# a thumbprint is copied from the certificate dialog are dropped), or an error.
function ConvertTo-DeckThumbprint {
    param([string]$Text)
    $marks = [string][char]0x200E + [char]0x200F
    $clean = (($Text -replace '\s', '').Trim($marks.ToCharArray())).ToUpperInvariant()
    if ($clean -notmatch '^[0-9A-F]{40}$') { throw "-Thumbprint must be 40 hex digits (a certificate's SHA-1 thumbprint); got '$Text'." }
    return $clean
}

# Every .exe and .dll in the program folder: the files Windows will run, Microsoft's included.
function Get-DeckBinary {
    param([string]$Folder)
    $files = @(Get-ChildItem -LiteralPath $Folder -Recurse -File | Where-Object { $_.Extension -eq '.exe' -or $_.Extension -eq '.dll' } | Sort-Object FullName)
    return @($files | ForEach-Object { $_.FullName })
}

# Claude Deck's own binaries: ClaudeDeck.exe and the ClaudeDeck*.dll files beside it.
function Get-DeckOwnBinary {
    param([string]$Folder)
    $files = @(Get-ChildItem -LiteralPath $Folder -File | Where-Object { $_.Name -eq 'ClaudeDeck.exe' -or $_.Name -like 'ClaudeDeck*.dll' } | Sort-Object Name)
    if (-not ($files | Where-Object { $_.Name -eq 'ClaudeDeck.exe' })) { throw "ClaudeDeck.exe was not found in $Folder." }
    return @($files | ForEach-Object { $_.FullName })
}

# What Get-AuthenticodeSignature says about each file: signer, status, timestamp, and whether that
# is good enough to ship (Valid and timestamped, so it stays valid after the certificate expires; and,
# for the files in BoundPath, signed by the certificate with the given thumbprint).
function Get-DeckSignatureResult {
    param([string[]]$Path, [string]$Thumbprint, [string[]]$BoundPath)
    foreach ($file in $Path) {
        $sig = Get-AuthenticodeSignature -LiteralPath $file
        $signer = ''
        $print = ''
        if ($sig.SignerCertificate) {
            $signer = $sig.SignerCertificate.Subject
            $print = $sig.SignerCertificate.Thumbprint
        }
        $stamped = [bool]$sig.TimeStamperCertificate
        $bound = $BoundPath -contains $file
        $problem = ''
        if ($sig.Status -ne 'Valid') {
            $problem = "status is $($sig.Status)"
        } elseif (-not $stamped) {
            $problem = 'signed without a timestamp'
        } elseif ($Thumbprint -and $bound -and ($print.ToUpperInvariant() -ne $Thumbprint)) {
            $problem = "signed by certificate $print, not the one named with -Thumbprint"
        }
        [pscustomobject]@{
            Path        = $file
            Name        = Split-Path -Leaf $file
            Status      = [string]$sig.Status
            Signer      = $signer
            Thumbprint  = $print
            Timestamped = $stamped
            Bound       = $bound
            Ok          = ($problem -eq '')
            Problem     = $problem
        }
    }
}

# Prints each of the files that matter most (those in BoundPath, and any that fail) and one line
# counting the rest.
function Show-DeckSignatureResult {
    param([object[]]$Result)
    $quiet = 0
    foreach ($r in $Result) {
        if ($r.Ok -and -not $r.Bound) { $quiet++; continue }
        if ($r.Ok) {
            Write-Host ("  OK      {0}  signed by {1}" -f $r.Name, $r.Signer)
        } else {
            $who = ''
            if ($r.Signer) { $who = "  (signer: $($r.Signer))" }
            Write-Host ("  REFUSED {0}  {1}{2}" -f $r.Name, $r.Problem, $who)
        }
    }
    if ($quiet -gt 0) { Write-Host "  OK      $quiet other files, each valid and timestamped" }
}

# Stops unless every file is validly signed and timestamped (and the files in BoundPath are signed
# by the certificate with the given thumbprint, when there is one). Returns the results.
function Assert-DeckSigned {
    param([string[]]$Path, [string]$Thumbprint, [string[]]$BoundPath)
    $results = @(Get-DeckSignatureResult -Path $Path -Thumbprint $Thumbprint -BoundPath $BoundPath)
    Show-DeckSignatureResult -Result $results
    $bad = @($results | Where-Object { -not $_.Ok })
    if ($bad.Count -gt 0) {
        $names = ($bad | Select-Object -First 8 | ForEach-Object { $_.Name }) -join ', '
        throw "$($bad.Count) of $($results.Count) files are not validly signed and timestamped (or not signed by the named certificate): $names."
    }
    return $results
}

# The owner's turn: lists the files to sign, waits for Enter, then checks them (and CheckPath, the
# wider set that must already be signed). Q stops the build.
function Wait-DeckSigning {
    param([string]$What, [string[]]$Path, [string[]]$CheckPath, [string]$Thumbprint)
    Write-Output ''
    Write-Output "SIGN $What NOW. Use your own signing script on these files, then come back here:"
    foreach ($file in $Path) { Write-Output "  $file" }
    if ($CheckPath.Count -gt $Path.Count) { Write-Output "(All $($CheckPath.Count) .exe and .dll files in the folder are checked; the rest arrive signed.)" }
    if ($Thumbprint) { Write-Output "They must be signed by the certificate with thumbprint $Thumbprint." }
    while ($true) {
        $answer = Read-Host 'Press Enter when they are signed to check them (or type Q to stop)'
        if ($answer -match '^\s*[qQ]') { throw 'Stopped by request before the files were signed.' }
        try {
            [void](Assert-DeckSigned -Path $CheckPath -Thumbprint $Thumbprint -BoundPath $Path)
            return
        } catch {
            Write-Warning $_.Exception.Message
            Write-Warning 'Sign the ones marked REFUSED, then press Enter again.'
        }
    }
}

# SHA-256 of every file in a folder, keyed by its path inside the folder.
function Get-DeckFolderHash {
    param([string]$Folder)
    $base = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
    $map = @{}
    foreach ($f in (Get-ChildItem -LiteralPath $base -Recurse -File)) {
        $map[$f.FullName.Substring($base.Length + 1)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    }
    return $map
}

# What differs between two Get-DeckFolderHash snapshots (none: identical).
function Compare-DeckFolderHash {
    param([hashtable]$Before, [hashtable]$After)
    $diff = New-Object System.Collections.Generic.List[string]
    foreach ($key in ($Before.Keys | Sort-Object)) {
        if (-not $After.ContainsKey($key)) { $diff.Add("removed: $key") }
        elseif ($After[$key] -ne $Before[$key]) { $diff.Add("changed: $key") }
    }
    foreach ($key in ($After.Keys | Sort-Object)) {
        if (-not $Before.ContainsKey($key)) { $diff.Add("added: $key") }
    }
    return $diff.ToArray()
}

function Invoke-DeckInstallerBuild {
    $version = Get-DeckVersion
    Write-Output "Claude Deck $version installer"

    $pin = ''
    if ($Thumbprint) {
        $pin = ConvertTo-DeckThumbprint -Text $Thumbprint
        if ($SkipSigning) { Write-Warning 'SkipSigning: -Thumbprint is not used.' }
    }

    # 1. A signed release is built from the tagged commit, in a clean checkout.
    if (-not $SkipSigning -and -not $AllowUntagged) {
        $problems = @(Get-DeckSourceProblem -Repo $root -Version $version)
        if ($problems.Count -gt 0) {
            $problems | ForEach-Object { Write-Warning $_ }
            throw "This is not a clean checkout of the tag v$version. Check out the tag in a clean clone, or add -AllowUntagged for a test build (named ...-untagged.msi)."
        }
    }

    # What the finished file is called: only a tagged, signed build carries the name the update check offers.
    $suffix = ''
    if ($SkipSigning) { $suffix = '-unsigned' } elseif ($AllowUntagged) { $suffix = '-untagged' }
    $releaseName = "ClaudeDeck-$version-x64$suffix"
    $holdingName = "ClaudeDeck-$version-x64-pending"
    if ($SkipSigning) {
        Write-Warning 'SkipSigning: this build is for testing only. Neither the program nor the MSI is signed.'
    } elseif ($AllowUntagged) {
        Write-Warning 'AllowUntagged: this build may not be the tagged release. Its file name ends in -untagged and the update check never offers it.'
    }

    # 2. Tools.
    $dotnet = Get-DeckDotnet
    if (-not $dotnet) {
        throw 'The .NET SDK (version 8 or later) was not found. Get it from https://dotnet.microsoft.com/download, open a new PowerShell window, then run this again.'
    }
    Write-Output 'Checking the WiX Toolset package (restored from NuGet).'
    & $dotnet restore $installerProject --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The WiX Toolset package could not be restored (dotnet restore exit code $LASTEXITCODE). The lines above say why; NuGet (nuget.org) must be reachable." }

    # 3. The program, self-contained so the PC needs no .NET. A build into a folder (not a publish)
    # is what carries the window's compiled XAML. The output folder ends in a separator: the build
    # joins some file names straight onto it.
    if (Test-Path -LiteralPath $programDir) { Remove-Item -LiteralPath $programDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $programDir, $msiDir | Out-Null
    Write-Output 'Building the program (self-contained, win-x64, Release).'
    & $dotnet build $appProject -c Release -r win-x64 --self-contained true -o ($programDir + '/') --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The program did not build (dotnet build exit code $LASTEXITCODE). The lines above say why." }
    $own = @(Get-DeckOwnBinary -Folder $programDir)
    $everything = @(Get-DeckBinary -Folder $programDir)

    # 4. Signing stop 1: Claude Deck's own binaries; every .exe and .dll must be signed when it passes.
    if (-not $SkipSigning) {
        Wait-DeckSigning -What "CLAUDE DECK'S OWN FILES ($($own.Count))" -Path $own -CheckPath $everything -Thumbprint $pin
        Write-Output "All $($everything.Count) .exe and .dll files are validly signed and timestamped."
    }

    # 5. The MSI, from the (now signed) program folder, under a holding name. A snapshot of the folder
    # is compared after the build: the MSI must hold exactly the files that were checked.
    Write-Output 'Taking a SHA-256 snapshot of the program folder.'
    $snapshot = Get-DeckFolderHash -Folder $programDir
    $pending = Join-Path $msiDir "$holdingName.msi"
    $final = Join-Path $msiDir "$releaseName.msi"
    foreach ($stale in @($pending, $final)) {
        if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Force }
    }
    # Intermediate files of an earlier run go too: the files signed since then have to be read again.
    foreach ($leftover in @((Join-Path $root 'installer\obj'), (Join-Path $root 'installer\bin'))) {
        if (Test-Path -LiteralPath $leftover) { Remove-Item -LiteralPath $leftover -Recurse -Force }
    }
    $buildStarted = Get-Date
    try {
        Write-Output 'Building the MSI.'
        & $dotnet build $installerProject -c Release "-p:DeckPublishDir=$programDir" "-p:OutputName=$holdingName" -o ($msiDir + '/') --nologo
        if ($LASTEXITCODE -ne 0) { throw "The MSI did not build (dotnet build exit code $LASTEXITCODE). The lines above say why." }
        if (-not (Test-Path -LiteralPath $pending)) { throw "The build finished, but $pending is missing." }
        # A build that finds nothing to do leaves an older file in place: this one must be from now.
        if ((Get-Item -LiteralPath $pending).LastWriteTime -lt $buildStarted) { throw "$pending is older than this run, so it was not rebuilt." }
        $changes = @(Compare-DeckFolderHash -Before $snapshot -After (Get-DeckFolderHash -Folder $programDir))
        if ($changes.Count -gt 0) {
            $changes | Select-Object -First 10 | ForEach-Object { Write-Warning $_ }
            throw "The program folder changed after it was checked ($($changes.Count) files), so the MSI may not hold what was signed. Run the build again."
        }
        Write-Output 'The program folder is unchanged since it was checked.'

        # 6. Signing stop 2: the MSI, still under its holding name. It gets its release name only
        # when the check passes.
        if (-not $SkipSigning) {
            Wait-DeckSigning -What 'THE MSI (the -pending file)' -Path @($pending) -CheckPath @($pending) -Thumbprint $pin
            Write-Output 'The MSI is validly signed and timestamped.'
        }
        Move-Item -LiteralPath $pending -Destination $final
    } finally {
        foreach ($leftover in @($pending, [System.IO.Path]::ChangeExtension($pending, '.wixpdb'))) {
            if (Test-Path -LiteralPath $leftover) { Remove-Item -LiteralPath $leftover -Force -ErrorAction SilentlyContinue }
        }
    }

    # 7. What to do with it.
    $hash = (Get-FileHash -LiteralPath $final -Algorithm SHA256).Hash
    Write-Output ''
    Write-Output "File:    $final"
    Write-Output "SHA-256: $hash"
    if ($SkipSigning) {
        Write-Warning 'This is an unsigned test build. Do not upload it to a release.'
    } elseif ($AllowUntagged) {
        Write-Warning 'This is an untagged test build. Do not upload it to a release.'
    } else {
        Write-Output 'Once the release for this version exists on GitHub, upload the MSI with:'
        Write-Output "gh release upload v$version `"$final`""
        Write-Output 'Installed copies are offered the release once this file is attached to it.'
    }
}

# Dot-sourcing this file (to test the checks) loads the functions and builds nothing.
if ($MyInvocation.InvocationName -ne '.') {
    Invoke-DeckInstallerBuild
}
