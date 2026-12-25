# Installs the Split Screen mod on Windows: finds the game, puts BepInEx and the newest version of the mod into the
# game and into its server.
# Run it again to update. The game's details are in game.conf. Keep it working with Windows PowerShell 5.1.
param(
    [string]$GameDir,   # the game's folder, if it isn't found by itself
    [switch]$Uninstall, # take the mod out again
    [string]$From,      # install this SplitScreen.dll instead of downloading the newest one
    [switch]$Yes        # don't ask anything
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # the progress bar makes downloads many times slower
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch {}

$conf = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game.conf') | ForEach-Object { if ($_ -match '^(\w+)=(.*)$') { $conf[$matches[1]] = $matches[2].Trim() } }
$name = $conf.NAME

$bepinex = '1.733.2'
$bepinexUrl = if ($env:BEPINEX_URL) { $env:BEPINEX_URL } else { "https://thunderstore.io/package/download/BepInEx/BepInExPack_V_Rising/$bepinex/" }
$bepinexSha = 'eabfb53d80bed427ddbd1ecf8af4dcd6e82e152809d44ab3218d0a09984f491c'
$modUrl = if ($env:MOD_URL) { $env:MOD_URL } else { "https://github.com/$($conf.REPO)/releases/latest/download/SplitScreen.dll" }
$mark = 'BepInEx\.installed-by-splitscreen'
$server = 'VRising_Server'
# What the pack puts beside the game. Which of these were not there before is noted, to be removed again later.
$packFiles = 'BepInEx', 'dotnet', 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'changelog.txt'

function Fail($text) { Write-Host ""; Write-Host $text -ForegroundColor Red; exit 1 }

function Test-Game($dir) { $dir -and (Test-Path -LiteralPath (Join-Path $dir $conf.EXE_WIN) -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $dir $server) -PathType Container) }

function Get-SteamRoots {
    foreach ($key in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam') {
        try {
            $p = Get-ItemProperty -Path $key -ErrorAction Stop
            foreach ($v in $p.SteamPath, $p.InstallPath) { if ($v) { $v -replace '/', '\' } }
        } catch {}
    }
    if (${env:ProgramFiles(x86)}) { Join-Path ${env:ProgramFiles(x86)} 'Steam' }
}

function Find-Games {
    $found = @()
    foreach ($root in Get-SteamRoots) {
        if (-not (Test-Path -LiteralPath (Join-Path $root 'steamapps'))) { continue }
        $libs = @($root)
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in Select-String -LiteralPath $vdf -Pattern '^\s*"path"\s*"(.*)"\s*$') { $libs += $m.Matches[0].Groups[1].Value -replace '\\\\', '\' }
        }
        foreach ($lib in $libs) {
            $manifest = Join-Path $lib "steamapps\appmanifest_$($conf.APPID).acf"
            if (-not (Test-Path -LiteralPath $manifest)) { continue }
            $folder = $conf.FOLDER
            $m = Select-String -LiteralPath $manifest -Pattern '^\s*"installdir"\s*"(.*)"\s*$' | Select-Object -First 1
            if ($m) { $folder = $m.Matches[0].Groups[1].Value }
            $found += Join-Path $lib "steamapps\common\$folder"
        }
    }
    $found | Where-Object { Test-Game $_ } | ForEach-Object { (Get-Item -LiteralPath $_).FullName } | Sort-Object -Unique
}

# The newest release; if that can't be had, the copy that came with this installer.
function Get-Mod($to) {
    if ($From) { Copy-Item -LiteralPath $From -Destination $to; return }
    Write-Host 'Looking for the newest version of the mod...'
    try {
        Invoke-WebRequest -Uri $modUrl -OutFile $to -UseBasicParsing
        Write-Host 'Downloaded it.'; return
    } catch {}
    $bundled = Join-Path $PSScriptRoot 'SplitScreen.dll'
    if (Test-Path -LiteralPath $bundled) {
        Copy-Item -LiteralPath $bundled -Destination $to
        Write-Host "It can't be downloaded right now. Using the version that came with this installer."; return
    }
    Fail "The mod can't be downloaded. Check the internet connection."
}

function Get-Pack($tmp) {
    $pack = Join-Path $tmp 'pack\BepInExPack_V_Rising'
    if (Test-Path -LiteralPath $pack) { return $pack }
    Write-Host "Downloading BepInExPack V Rising $bepinex (the mod loader)..."
    $zip = Join-Path $tmp 'bepinex.zip'
    try { Invoke-WebRequest -Uri $bepinexUrl -OutFile $zip -UseBasicParsing }
    catch { Fail "BepInEx can't be downloaded. Check the internet connection." }
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $bepinexSha) { Fail 'The BepInEx download is damaged (wrong checksum). Run the installer again.' }
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $tmp 'pack')
    return $pack
}

# Sets "key = value" in an ini file that has the key already.
function Set-Ini($file, $section, $key, $value) {
    if (-not (Test-Path -LiteralPath $file)) { return }
    $inside = $false
    $lines = Get-Content -LiteralPath $file | ForEach-Object {
        if ($_ -match '^\[') { $inside = $_.Trim() -eq "[$section]" }
        if ($inside -and $_ -match "^$key\s*=") { "$key = $value" } else { $_ }
    }
    Set-Content -LiteralPath $file -Value $lines
}

function Install-BepInEx($dir, $tmp) {
    if (Test-Path -LiteralPath (Join-Path $dir 'BepInEx\core\BepInEx.dll')) { Fail "BepInEx 5 is installed in $dir. This mod needs BepInEx 6: remove BepInEx 5 first." }
    if ((Test-Path -LiteralPath (Join-Path $dir 'BepInEx\core\BepInEx.Core.dll')) -and (Test-Path -LiteralPath (Join-Path $dir 'winhttp.dll'))) { Write-Host "BepInEx is there already in $dir."; return }
    $pack = Get-Pack $tmp
    $new = @($packFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dir $_)) })
    Get-ChildItem -LiteralPath $pack -Force | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $dir -Recurse -Force }
    if ($new -contains 'BepInEx') {
        Set-Content -LiteralPath (Join-Path $dir $mark) -Value $new
        # The pack opens a second window with its log.
        Set-Ini (Join-Path $dir 'BepInEx\config\BepInEx.cfg') 'Logging.Console' 'Enabled' 'false'
    }
}

function Backup-Saves {
    if (-not $env:USERPROFILE) { return }
    $saves = Join-Path $env:USERPROFILE 'AppData\LocalLow\Stunlock Studios\VRising\CloudSaves'
    $backup = "$saves-before-split-screen"
    if ((Test-Path -LiteralPath $saves) -and -not (Test-Path -LiteralPath $backup)) {
        Copy-Item -LiteralPath $saves -Destination $backup -Recurse
        Write-Host "Your saves are backed up in: $backup"
    }
}

Write-Host "Split Screen for $name"
if ($GameDir) {
    if (-not (Test-Game $GameDir)) { Fail "$name is not in $GameDir" }
    $games = @((Get-Item -LiteralPath $GameDir).FullName)
} else {
    $games = @(Find-Games)
    if (-not $games -and -not $Yes) {
        Write-Host "$name wasn't found. Drag the game's folder into this window (in Steam: Manage, Browse local files) and press Enter:"
        $typed = "$(Read-Host)".Trim().Trim('"')
        if (Test-Game $typed) { $games = @($typed) }
    }
    if (-not $games) { Fail "$name wasn't found. Run again with -GameDir followed by the game's folder." }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("splitscreen-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    if (-not $Uninstall) { $mod = Join-Path $tmp 'SplitScreen.dll'; Get-Mod $mod }
    foreach ($game in $games) {
        Write-Host ""; Write-Host "== $game"
        if ($Uninstall) {
            foreach ($dir in (Join-Path $game $server), $game) {
                $plugin = Join-Path $dir 'BepInEx\plugins\SplitScreen.dll'
                try { if (Test-Path -LiteralPath $plugin) { Remove-Item -LiteralPath $plugin -Force } }
                catch { Fail "Can't remove the mod. Is the game still running?" }
                $others = Get-ChildItem -LiteralPath (Join-Path $dir 'BepInEx\plugins') -Filter *.dll -Recurse -ErrorAction SilentlyContinue
                if ((Test-Path -LiteralPath (Join-Path $dir $mark)) -and -not $others) {
                    # Only names the pack has are removed, whatever the note says.
                    $made = @(Get-Content -LiteralPath (Join-Path $dir $mark))
                    foreach ($f in $packFiles) {
                        $p = Join-Path $dir $f
                        if (($made -contains $f) -and (Test-Path -LiteralPath $p)) { Remove-Item -LiteralPath $p -Recurse -Force }
                    }
                    Write-Host "Removed the mod and BepInEx from $dir."
                } else { Write-Host "Removed the mod from $dir. BepInEx stays: it was there before, or other mods use it." }
            }
            continue
        }
        try {
            Backup-Saves
            foreach ($dir in $game, (Join-Path $game $server)) {
                Install-BepInEx $dir $tmp
                New-Item -ItemType Directory -Force -Path (Join-Path $dir 'BepInEx\plugins') | Out-Null
                Copy-Item -LiteralPath $mod -Destination (Join-Path $dir 'BepInEx\plugins\SplitScreen.dll') -Force
            }
            # The game tells the programs it starts not to load mods. Its server shall.
            Set-Ini (Join-Path $game "$server\doorstop_config.ini") 'General' 'ignore_disable_switch' 'true'
        } catch { Fail "Can't write to $game. Close the game and try again; if it is under Program Files, right click install_windows.bat and Run as administrator.`n$($_.Exception.Message)" }
        Write-Host 'The mod is installed.'
    }
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host ""
if ($Uninstall) { Write-Host 'Done.' }
else { Write-Host 'Done. Start the game, then Play, Private Game. Another player presses Start on their controller to join.' -ForegroundColor Green }
exit 0
