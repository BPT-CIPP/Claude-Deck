# Runs the app against a throwaway data folder with Claude Code's own interface in the terminal
# pane, saves two pictures (the terminal pane, and the window around it), and closes it. No prompt
# is sent, so no model runs, and the app makes no request of its own. Sessions running elsewhere
# on this PC are listed, read only.
#
#   powershell -NoProfile -File tools\smoke-app.ps1 [-Picture <png>] [-Folder <folder to start in>]
#       [-Theme <theme id>] [-View sessions|history|settings|preferences|changes] [-Size <width,height>] [-Select outside|ended] [-Drop <file>|over:<file>] [-Keys <steps>] [-After <seconds>] [-Claude <claude path>] [-Switch] [-Installed] [-Program <ClaudeDeck.exe>]
#
# -Keys types into the pane through the browser's own key events once the session has started, steps
# separated by | (type:abc, key:shift+enter, key:ctrl+v, clip:<text>, raw:<bytes with \e \r \n>, wait:<ms>);
# -After is how many seconds to wait before the pictures (default 12). The clipboard's text is put back.
#
# By default it builds the Debug program and runs that. -Installed runs the program
# Start-ClaudeDeckApp.ps1 built into app\ as it is, to check an installed build. -Program runs any
# ClaudeDeck.exe as it is (the installer's publish folder, or the files of its administrative extract).
param(
  [string]$Picture = (Join-Path $env:TEMP 'claude-deck-smoke.png'),
  [string]$Folder = $env:USERPROFILE,
  [string]$Theme = '',
  [string]$View = '',
  [string]$Size = '',
  [string]$Select = '',
  [string]$Drop = '',
  [string]$Claude = '',
  [string]$Keys = '',
  [string]$After = '',
  [string]$Program = '',
  [switch]$Switch,
  [switch]$Installed
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ClaudeDeck.App\ClaudeDeck.App.csproj'

if ($Program) {
  $exe = Get-Item -LiteralPath $Program -ErrorAction SilentlyContinue
  if (-not $exe) { throw "$Program was not found." }
} elseif ($Installed) {
  $exe = Get-Item (Join-Path $root 'app\ClaudeDeck.exe') -ErrorAction SilentlyContinue
  if (-not $exe) { throw 'app\ClaudeDeck.exe was not found. Run Start-ClaudeDeckApp.ps1 -Build first.' }
} else {
  & dotnet build $project -c Debug --nologo -v q | Select-Object -Last 3
  if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
  $exe = Get-ChildItem (Join-Path $root 'src\ClaudeDeck.App\bin') -Recurse -Filter ClaudeDeck.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if (-not $exe) { throw 'ClaudeDeck.exe was not found after the build.' }
}

$data = Join-Path $env:TEMP ('claude-deck-smoke-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $data | Out-Null
if ($Theme -or $Claude) {
  $prefs = @{}
  if ($Theme) { $prefs.theme = $Theme }
  # A stand-in for claude.exe (a .js file runs under Node.js), for checks that need a known screen.
  if ($Claude) { $prefs.claudePath = $Claude }
  Set-Content -Path (Join-Path $data 'prefs.json') -Value ($prefs | ConvertTo-Json -Compress) -Encoding ASCII
}
$window = [IO.Path]::ChangeExtension($Picture, '.window.png')
Remove-Item $Picture, $window -ErrorAction SilentlyContinue
$env:CLAUDE_DECK_DATA = $data
$env:CLAUDE_DECK_CAPTURE = $Picture
# No lookup of the newest Claude Code on npm during the check.
$env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = '1'
$env:CLAUDE_DECK_CAPTURE_START = $Folder
$env:CLAUDE_DECK_CAPTURE_VIEW = $View
# Resized to this (pixels) before the picture, to check the window lays itself out again.
$env:CLAUDE_DECK_CAPTURE_SIZE = $Size
# outside: picks the outside session with the longest title; ended: ends the started session and picks it.
$env:CLAUDE_DECK_CAPTURE_SELECT = $Select
# Starts a second session, shows it, then shows the first again, as clicking away and back does.
if ($Switch) { $env:CLAUDE_DECK_CAPTURE_SWITCH = '1' }
# Drags this file (several: separated by |) over the terminal pane and, unless it starts with over:, drops it.
if ($Drop) { $env:CLAUDE_DECK_CAPTURE_DROP = $Drop }
if ($Keys) { $env:CLAUDE_DECK_CAPTURE_KEYS = $Keys }
if ($After) { $env:CLAUDE_DECK_CAPTURE_AFTER = $After }
try {
  $p = Start-Process -FilePath $exe.FullName -PassThru
  if ($p.WaitForExit(60000)) { "exit code: $($p.ExitCode)" } else { $p.Kill(); 'The app was still running after 60 seconds, and was ended.' }
  foreach ($file in $Picture, $window) {
    if (Test-Path $file) { "picture: $file ($((Get-Item $file).Length) bytes)" } else { "picture missing: $file" }
  }
  $log = Join-Path $data 'logs\claude-deck.log'
  if (Test-Path $log) { 'log:'; Get-Content $log -Tail 30 }
} finally {
  Remove-Item Env:CLAUDE_DECK_DATA, Env:CLAUDE_DECK_CAPTURE, Env:CLAUDE_DECK_CAPTURE_START, Env:CLAUDE_DECK_CAPTURE_VIEW, Env:CLAUDE_DECK_CAPTURE_SIZE, Env:CLAUDE_DECK_CAPTURE_SELECT, Env:CLAUDE_DECK_CAPTURE_SWITCH, Env:CLAUDE_DECK_CAPTURE_DROP, Env:CLAUDE_DECK_CAPTURE_DROP_AFTER, Env:CLAUDE_DECK_CAPTURE_KEYS, Env:CLAUDE_DECK_CAPTURE_AFTER, Env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC -ErrorAction SilentlyContinue
  Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
