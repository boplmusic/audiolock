# AudioLock installer
# Works two ways:
#   1) Locally, from a downloaded/cloned repo:  .\install.ps1   (or double-click Install-AudioLock.bat)
#   2) Remotely, as a one-liner:
#      irm https://raw.githubusercontent.com/boplmusic/audiolock/main/install.ps1 | iex
# Compiles src\AudioLock.cs with the .NET Framework 4.x C# compiler built into Windows,
# installs to %LOCALAPPDATA%\AudioLock, creates Desktop + Startup shortcuts, and launches AudioLock.
# No admin rights are needed to install. AudioLock asks for admin (UAC) only when Live Mode is toggled.

$ErrorActionPreference = 'Stop'
$RepoOwner  = 'boplmusic'
$RepoName   = 'audiolock'
$RepoBranch = 'main'
$RawBase    = "https://raw.githubusercontent.com/$RepoOwner/$RepoName/$RepoBranch"

function Write-Step($m) { Write-Host "[AudioLock] $m" -ForegroundColor Cyan }

# --- Locate the source -------------------------------------------------------
$scriptDir = $PSScriptRoot
if (-not $scriptDir -and $MyInvocation.MyCommand.Path) { $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path }

$installDir = Join-Path $env:LOCALAPPDATA 'AudioLock'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
$srcFile = $null

if ($scriptDir) {
    foreach ($cand in @((Join-Path $scriptDir 'src\AudioLock.cs'), (Join-Path $scriptDir 'AudioLock.cs'))) {
        if (Test-Path $cand) { $srcFile = $cand; break }
    }
}
if ($srcFile) {
    Write-Step "Using local source: $srcFile"
} else {
    $srcFile = Join-Path $installDir 'AudioLock.cs'
    $url = "$RawBase/src/AudioLock.cs"
    Write-Step "Downloading source: $url"
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $srcFile
}

# --- Locate the compiler -----------------------------------------------------
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw "Could not find the .NET Framework 4.x C# compiler (csc.exe). Enable '.NET Framework 4.8' in Windows Features and try again." }
Write-Step "Compiler: $csc"

# --- Stop a running AudioLock so the exe can be replaced ---------------------
$exe = Join-Path $installDir 'AudioLock.exe'
$running = Get-Process -Name AudioLock -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($running) { Write-Step "Closing running AudioLock..."; $running | Stop-Process -Force; Start-Sleep -Milliseconds 800 }

# --- Compile -----------------------------------------------------------------
Write-Step "Compiling AudioLock.exe..."
$tmpExe = Join-Path $installDir 'AudioLock.new.exe'
& $csc /nologo /target:winexe /optimize+ /out:"$tmpExe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll "$srcFile"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $tmpExe)) { throw "Compilation failed (csc exit code $LASTEXITCODE)." }
Move-Item -Force $tmpExe $exe
Write-Step "Installed: $exe ($((Get-Item $exe).Length) bytes)"

# --- Shortcuts ---------------------------------------------------------------
$ws = New-Object -ComObject WScript.Shell
foreach ($folder in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Startup'))) {
    $lnkPath = Join-Path $folder 'AudioLock.lnk'
    $lnk = $ws.CreateShortcut($lnkPath)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $installDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'AudioLock - glitch-free live audio'
    $lnk.Save()
    Write-Step "Shortcut: $lnkPath"
}

# --- Launch ------------------------------------------------------------------
Start-Process -FilePath $exe -WorkingDirectory $installDir
Write-Step "AudioLock is running in the system tray. Open it from the tray icon or the Desktop shortcut, then click Live Mode before playing."
