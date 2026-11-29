# Bonerooms Speedrun Mod installer for The Bonerooms.
# Installs BepInEx 5.4.23.6 (only if missing) and the mod DLL. It never downloads,
# copies or changes game files.
# If Windows blocks this script, run it with:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
[CmdletBinding()]
param(
    [string]$GamePath
)

$ErrorActionPreference = 'Stop'
$scriptDir = $PSScriptRoot
$modDllName = 'BoneroomsSpeedrunMod.dll'
$bepInExZipName = 'BepInEx_win_x64_5.4.23.6.zip'
$gameFolderName = 'The Bonerooms'

function Stop-WithError {
    param([string]$Message)
    Write-Host ''
    Write-Host "ERROR: $Message" -ForegroundColor Red
    exit 1
}

function Test-GameFolder {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return $false }
    if (-not (Test-Path -LiteralPath (Join-Path $Path 'Bonerooms.exe') -PathType Leaf)) { return $false }
    if (-not (Test-Path -LiteralPath (Join-Path $Path 'Bonerooms_Data') -PathType Container)) { return $false }
    return $true
}

function Get-SteamLibraries {
    $libraries = New-Object System.Collections.Generic.List[string]
    $candidates = New-Object System.Collections.Generic.List[string]
    $candidates.Add('C:\Program Files (x86)\Steam')

    foreach ($key in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
        try {
            $value = (Get-ItemProperty -LiteralPath $key -Name 'SteamPath' -ErrorAction Stop).SteamPath
            if ($value) { $candidates.Add($value) }
        } catch {
        }
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            if (-not $libraries.Contains($candidate)) { $libraries.Add($candidate) }
            $vdf = Join-Path $candidate 'steamapps\libraryfolders.vdf'
            if (Test-Path -LiteralPath $vdf) {
                foreach ($line in Get-Content -LiteralPath $vdf) {
                    if ($line -match '"path"\s+"([^"]+)"') {
                        $path = $Matches[1].Replace('\\', '\')
                        if (-not $libraries.Contains($path)) { $libraries.Add($path) }
                    } elseif ($line -match '^\s*"\d+"\s+"([^"]+)"') {
                        $path = $Matches[1].Replace('\\', '\')
                        if (-not $libraries.Contains($path)) { $libraries.Add($path) }
                    }
                }
            }
        }
    }
    return $libraries
}

Write-Host 'Bonerooms Speedrun Mod installer'
Write-Host ''

if (Get-Process -Name 'Bonerooms' -ErrorAction SilentlyContinue) {
    Write-Host 'The game is running. Close the game first, then run the installer again.' -ForegroundColor Yellow
    exit 1
}

if (-not (Test-Path -LiteralPath (Join-Path $scriptDir $modDllName))) {
    Stop-WithError "Missing $modDllName next to install.ps1. Keep all files from the zip in the same folder."
}
if (-not (Test-Path -LiteralPath (Join-Path $scriptDir $bepInExZipName))) {
    Stop-WithError "Missing $bepInExZipName next to install.ps1. Keep all files from the zip in the same folder."
}

$game = $null
if ($GamePath) {
    $game = $GamePath.Trim().Trim('"').TrimEnd('\')
    if (-not (Test-GameFolder $game)) {
        Stop-WithError "The folder '$game' does not look like The Bonerooms: Bonerooms.exe and Bonerooms_Data were not found. Nothing was changed."
    }
} else {
    foreach ($library in (Get-SteamLibraries)) {
        $candidate = Join-Path $library "steamapps\common\$gameFolderName"
        if (Test-GameFolder $candidate) {
            $game = $candidate
            break
        }
    }
    if (-not $game) {
        Write-Host 'The Bonerooms was not found in the default Steam location or in the Steam library folders.'
        $answer = Read-Host 'Enter the full path to the game folder (for example C:\Program Files (x86)\Steam\steamapps\common\The Bonerooms)'
        if ([string]::IsNullOrWhiteSpace($answer)) {
            Stop-WithError 'No game folder was provided. Nothing was changed.'
        }
        $game = $answer.Trim().Trim('"').TrimEnd('\')
        if (-not (Test-GameFolder $game)) {
            Stop-WithError "The folder '$game' does not look like The Bonerooms: Bonerooms.exe and Bonerooms_Data were not found. Nothing was changed."
        }
    }
}

Write-Host "Game folder: $game"

$sourceDll = Join-Path $scriptDir $modDllName
$bepInExZip = Join-Path $scriptDir $bepInExZipName
$coreDll = Join-Path $game 'BepInEx\core\BepInEx.dll'

if (Test-Path -LiteralPath $coreDll) {
    $bepInExVersion = (Get-Item -LiteralPath $coreDll).VersionInfo.FileVersion
    $bepInExStatus = 'already installed, left unchanged'
    Write-Host "BepInEx is already installed ($bepInExVersion). Leaving it unchanged."
} else {
    Write-Host 'BepInEx is missing. Installing BepInEx 5.4.23.6 from the bundled zip...'
    try {
        Expand-Archive -LiteralPath $bepInExZip -DestinationPath $game -Force
    } catch {
        Stop-WithError "Could not extract BepInEx: $($_.Exception.Message)"
    }
    if (-not (Test-Path -LiteralPath $coreDll)) {
        Stop-WithError 'BepInEx extraction finished but BepInEx\core\BepInEx.dll is missing. Nothing else was changed.'
    }
    $bepInExStatus = 'installed now'
    Write-Host 'BepInEx installed.'
}

$pluginsDir = Join-Path $game 'BepInEx\plugins'
if (-not (Test-Path -LiteralPath $pluginsDir)) {
    New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
}

$targetDll = Join-Path $pluginsDir $modDllName
try {
    Copy-Item -LiteralPath $sourceDll -Destination $targetDll -Force
} catch {
    Stop-WithError "Could not copy the mod DLL into '$pluginsDir': $($_.Exception.Message) If the game is in Program Files, run this script from an elevated PowerShell window."
}

$sourceHash = (Get-FileHash -LiteralPath $sourceDll -Algorithm SHA256).Hash
$targetHash = (Get-FileHash -LiteralPath $targetDll -Algorithm SHA256).Hash
$version = (Get-Item -LiteralPath $targetDll).VersionInfo.ProductVersion
if (-not $version) { $version = (Get-Item -LiteralPath $targetDll).VersionInfo.FileVersion }

Write-Host ''
Write-Host 'Verification'
Write-Host "  Mod version      : $version"
Write-Host "  Source SHA-256   : $sourceHash"
Write-Host "  Installed SHA-256: $targetHash"
if ($sourceHash -ne $targetHash) {
    Stop-WithError 'The installed DLL does not match the DLL next to the script. The mod may not load.'
}
Write-Host '  Hash check       : OK' -ForegroundColor Green

Write-Host ''
Write-Host 'Bonerooms Speedrun Mod installed successfully.' -ForegroundColor Green
Write-Host "  Game folder : $game"
Write-Host "  BepInEx     : $(Join-Path $game 'BepInEx') ($bepInExStatus)"
Write-Host "  Mod DLL     : $targetDll"
Write-Host ''
Write-Host 'Next step: launch the game and press Insert to open the mod menu.'
exit 0
