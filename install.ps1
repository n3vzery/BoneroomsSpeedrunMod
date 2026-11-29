# Bonerooms Speedrun Mod installer for The Bonerooms.
#
# Two modes:
#   Remote (default):  irm https://raw.githubusercontent.com/sambukuper/BoneroomsSpeedrunMod/main/install.ps1 | iex
#                      Downloads the release package, verifies the mod DLL by SHA-256 and installs from it.
#   Local (offline):   run this script from the extracted release zip, next to BoneroomsSpeedrunMod.dll
#                      and BepInEx_win_x64_5.4.23.6.zip.
#
# Both modes: find the game (Steam default path and libraryfolders.vdf, or -GamePath), refuse to run
# while the game is running, install BepInEx only if it is missing, verify the installed DLL by
# SHA-256, and never download, copy or change game files.
#
# If Windows blocks a local script, run it with:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
[CmdletBinding()]
param(
    [string]$GamePath
)

$ErrorActionPreference = 'Stop'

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

function Invoke-BoneroomsInstaller {
    param([string]$RequestedGamePath)

    $modDllName = 'BoneroomsSpeedrunMod.dll'
    $bepInExZipName = 'BepInEx_win_x64_5.4.23.6.zip'
    $gameFolderName = 'The Bonerooms'
    $releaseZipUrl = 'https://github.com/sambukuper/BoneroomsSpeedrunMod/releases/download/v0.1.0/BoneroomsSpeedrunMod-v0.1.0.zip'
    $expectedModDllSha256 = '3BDF10129819040A0401955A905F7E4F43A798C6CEA2AFFFA55FBFFE99F850DF'

    $tempDir = $null
    $failed = $false

    try {
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        } catch {
        }

        Write-Host 'Bonerooms Speedrun Mod installer'
        Write-Host ''

        if (Get-Process -Name 'Bonerooms' -ErrorAction SilentlyContinue) {
            throw 'The game is running. Close the game first, then run the installer again.'
        }

        $game = $null
        if ($RequestedGamePath) {
            $game = $RequestedGamePath.Trim().Trim('"').TrimEnd('\')
            if (-not (Test-GameFolder $game)) {
                throw "The folder '$game' does not look like The Bonerooms: Bonerooms.exe and Bonerooms_Data were not found. Nothing was changed."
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
                    throw 'No game folder was provided. Nothing was changed.'
                }
                $game = $answer.Trim().Trim('"').TrimEnd('\')
                if (-not (Test-GameFolder $game)) {
                    throw "The folder '$game' does not look like The Bonerooms: Bonerooms.exe and Bonerooms_Data were not found. Nothing was changed."
                }
            }
        }

        Write-Host "Game folder: $game"

        $sourceDll = $null
        $sourceBepInExZip = $null

        if ($PSScriptRoot) {
            $localDll = Join-Path $PSScriptRoot $modDllName
            $localBepInExZip = Join-Path $PSScriptRoot $bepInExZipName
            if ((Test-Path -LiteralPath $localDll) -and (Test-Path -LiteralPath $localBepInExZip)) {
                $sourceDll = $localDll
                $sourceBepInExZip = $localBepInExZip
            }
        }

        if ($sourceDll) {
            Write-Host 'Using the local package next to the script (offline mode).'
        } else {
            Write-Host 'Downloading the release package...'
            $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ('bonerooms-mod-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

            $downloadedZip = Join-Path $tempDir 'release.zip'
            $oldProgress = $ProgressPreference
            $ProgressPreference = 'SilentlyContinue'
            try {
                Invoke-WebRequest -Uri $releaseZipUrl -OutFile $downloadedZip -UseBasicParsing
            } finally {
                $ProgressPreference = $oldProgress
            }
            Expand-Archive -LiteralPath $downloadedZip -DestinationPath $tempDir -Force

            $sourceDll = Join-Path $tempDir $modDllName
            $sourceBepInExZip = Join-Path $tempDir $bepInExZipName
            if (-not (Test-Path -LiteralPath $sourceDll)) {
                throw 'The downloaded release package does not contain BoneroomsSpeedrunMod.dll.'
            }
            if (-not (Test-Path -LiteralPath $sourceBepInExZip)) {
                throw 'The downloaded release package does not contain the BepInEx zip.'
            }

            $downloadedHash = (Get-FileHash -LiteralPath $sourceDll -Algorithm SHA256).Hash
            if ($downloadedHash -ne $expectedModDllSha256) {
                throw "The downloaded mod DLL failed the integrity check (expected $expectedModDllSha256, got $downloadedHash). Nothing was installed."
            }
            Write-Host 'Release package downloaded and verified.'
        }

        $coreDll = Join-Path $game 'BepInEx\core\BepInEx.dll'
        if (Test-Path -LiteralPath $coreDll) {
            $bepInExVersion = (Get-Item -LiteralPath $coreDll).VersionInfo.FileVersion
            $bepInExStatus = 'already installed, left unchanged'
            Write-Host "BepInEx is already installed ($bepInExVersion). Leaving it unchanged."
        } else {
            Write-Host 'BepInEx is missing. Installing BepInEx 5.4.23.6 from the bundled zip...'
            try {
                Expand-Archive -LiteralPath $sourceBepInExZip -DestinationPath $game -Force
            } catch {
                throw "Could not extract BepInEx: $($_.Exception.Message)"
            }
            if (-not (Test-Path -LiteralPath $coreDll)) {
                throw 'BepInEx extraction finished but BepInEx\core\BepInEx.dll is missing. Nothing else was changed.'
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
            throw "Could not copy the mod DLL into '$pluginsDir': $($_.Exception.Message) If the game is in Program Files, run this script from an elevated PowerShell window."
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
            throw 'The installed DLL does not match the source DLL. The mod may not load.'
        }
        Write-Host '  Hash check       : OK' -ForegroundColor Green

        Write-Host ''
        Write-Host 'Bonerooms Speedrun Mod installed successfully.' -ForegroundColor Green
        Write-Host "  Game folder : $game"
        Write-Host "  BepInEx     : $(Join-Path $game 'BepInEx') ($bepInExStatus)"
        Write-Host "  Mod DLL     : $targetDll"
        Write-Host ''
        Write-Host 'Next step: launch the game and press Insert to open the mod menu.'
    } catch {
        $failed = $true
        Write-Host ''
        Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    } finally {
        if ($tempDir) {
            if (Test-Path -LiteralPath $tempDir) {
                try {
                    Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
                } catch {
                }
            }
        }
    }

    if ($failed) {
        if ($PSScriptRoot) { exit 1 }
        return
    }
}

Invoke-BoneroomsInstaller -RequestedGamePath $GamePath
