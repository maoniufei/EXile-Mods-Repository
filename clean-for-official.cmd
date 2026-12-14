@echo off
setlocal
set "LX_SELF=%~f0"
set "LX_DIR=%~dp0"
set "LX_ARGS=%*"
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -Command "$t=[IO.File]::ReadAllText($env:LX_SELF); $i=$t.LastIndexOf('# BEGIN_PS'); & ([scriptblock]::Create($t.Substring($i)))"
set "RC=%ERRORLEVEL%"
if "%~1"=="" (
    echo.
    pause
)
exit /b %RC%
# BEGIN_PS
$ErrorActionPreference = 'Stop'

function Test-LocalExileRoot([string]$dir) {
    if (-not $dir -or -not (Test-Path -LiteralPath $dir -PathType Container)) { return $false }
    $hasData = Test-Path -LiteralPath (Join-Path $dir 'data') -PathType Container
    if (-not $hasData) { return $false }
    $hasClient = Test-Path -LiteralPath (Join-Path $dir 'Client') -PathType Container
    $hasExe = Test-Path -LiteralPath (Join-Path $dir 'LocalExile.exe') -PathType Leaf
    $hasSrc = Test-Path -LiteralPath (Join-Path $dir 'src\GameServer.Gateway') -PathType Container
    return ($hasClient -or $hasExe -or $hasSrc)
}

function Select-LocalExileFolder([string]$initialDir) {
    Add-Type -AssemblyName System.Windows.Forms | Out-Null
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = 'Select your LocalExile folder (the folder containing data\, Client\, and Mods\)'
    $dlg.ShowNewFolderButton = $false
    if ($initialDir -and (Test-Path -LiteralPath $initialDir)) {
        $dlg.SelectedPath = $initialDir
    }
    if ($dlg.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) {
        return $null
    }
    return $dlg.SelectedPath
}

function Remove-IfExists([string]$path, [string]$label) {
    if (Test-Path -LiteralPath $path) {
        Remove-Item -LiteralPath $path -Recurse -Force
        Write-Host "  [removed] $label" -ForegroundColor Gray
        return $true
    }
    return $false
}

$TargetDir = ''
$Yes = $false
$rawArgs = $env:LX_ARGS
if ($rawArgs) {
    $tokens = @([regex]::Matches($rawArgs, '"([^"]*)"|(\S+)') | ForEach-Object {
        if ($_.Groups[1].Success) { $_.Groups[1].Value } else { $_.Groups[2].Value }
    })
    for ($k = 0; $k -lt $tokens.Count; $k++) {
        $tok = $tokens[$k]
        if ($tok -ieq '-Yes' -or $tok -ieq '/y' -or $tok -ieq '-y') {
            $Yes = $true
        } elseif ($tok -ieq '-TargetDir' -and ($k + 1) -lt $tokens.Count) {
            $TargetDir = $tokens[++$k]
        } elseif (-not $tok.StartsWith('-') -and -not $TargetDir) {
            $TargetDir = $tok
        }
    }
}

Write-Host ''
Write-Host '====================================================================' -ForegroundColor Cyan
Write-Host '  LootSloot Mods - Clean EX-citing Leftovers for Official LocalExile' -ForegroundColor Cyan
Write-Host '====================================================================' -ForegroundColor Cyan
Write-Host ''

if (-not $TargetDir) {
    $scriptDir = ($env:LX_DIR).TrimEnd('\', '/')
    if (Test-LocalExileRoot $scriptDir) {
        $TargetDir = $scriptDir
        Write-Host "Detected LocalExile folder here: $TargetDir" -ForegroundColor Green
    } else {
        Write-Host 'Select your LocalExile folder in the popup window...' -ForegroundColor Yellow
        $TargetDir = Select-LocalExileFolder $scriptDir
        if (-not $TargetDir) {
            Write-Host 'Cancelled: no folder selected.' -ForegroundColor Yellow
            exit 1
        }
    }
}

$TargetDir = [IO.Path]::GetFullPath($TargetDir)
if (-not (Test-LocalExileRoot $TargetDir)) {
    Write-Host "ERROR: '$TargetDir' does not look like a LocalExile folder (expected data\ plus Client\, LocalExile.exe, or src\GameServer.Gateway\)." -ForegroundColor Red
    exit 1
}

# Check for running game or server processes
$running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
    $_.ProcessName -match '^(GameServer\.(Gateway|Auth|Patch)|PathOfExile|Game\.patched)'
})
if ($running.Count -gt 0) {
    $names = ($running | Select-Object -ExpandProperty ProcessName -Unique) -join ', '
    Write-Host "ERROR: Close Path of Exile and stop all LocalExile servers in Waypoint before running this tool." -ForegroundColor Red
    Write-Host "Still running: $names" -ForegroundColor Red
    exit 1
}

$ourIds = @(
    'atlasexpansion',
    'bodyauras',
    'cosmeticdrops',
    'dynamicweather',
    'excitingitems',
    'expandedcurrencies',
    'harvestcrafts',
    'minionsrebuffed',
    'namesmith',
    'qol',
    'statecontrol'
)

Write-Host "Target folder: $TargetDir" -ForegroundColor White
Write-Host ''
Write-Host 'This will CLEAN:' -ForegroundColor Yellow
Write-Host '  - Old EX-citing databases: data\world.db*, data\client.db*, data\extract-stamps.json'
Write-Host '  - Old ContentPatch client edits (restores Client\Bundles2\_.index.bin from backup if present)'
Write-Host '  - Old copies of LootSloot''s 11 mods in Mods\Binaries\, Mods\Source\, and Client\Mods\'
Write-Host '  - Stale LECE cache (Client\Mods\.merged-cache\, .nativemods-ledger.json) and Game.patched*.exe'
Write-Host '  - Stale Gateway logs (logs\live-gateway.log / .err)'
Write-Host ''
Write-Host 'This will KEEP SAFE:' -ForegroundColor Green
Write-Host '  - Characters, stash, and accounts (data\characters.db*, data\auth.db*, data\saves.db*)'
Write-Host '  - Your mod settings & progress (data\mods\, data\moddata\)'
Write-Host '  - Any other third-party mods not in LootSloot''s 11-mod set'
Write-Host ''

if (-not $Yes) {
    $ans = Read-Host 'Continue? Type Y and press Enter'
    if ($ans -ine 'y' -and $ans -ine 'yes') {
        Write-Host 'Cancelled. Nothing was changed.' -ForegroundColor Yellow
        exit 0
    }
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupRoot = Join-Path $TargetDir "data\migration-backup-$stamp"

function Ensure-BackupDir([string]$root, [string]$sub = '') {
    $p = if ($sub) { Join-Path $root $sub } else { $root }
    if (-not (Test-Path -LiteralPath $p -PathType Container)) {
        New-Item -ItemType Directory -Path $p -Force | Out-Null
    }
    return $p
}

Write-Host ''
Write-Host '1) Checking Client\ for old EX-citing ContentPatch edits...' -ForegroundColor Cyan
$clientDir = Join-Path $TargetDir 'Client'
$cpDir = Join-Path $TargetDir 'data\content-patch'
$steamOrig = Join-Path $cpDir 'original_index.steam.bin'
$steamIndex = Join-Path $clientDir 'Bundles2\_.index.bin'
$localExileBundleDir = Join-Path $clientDir 'Bundles2\LocalExile'
$localExileBundleFile = Join-Path $localExileBundleDir 'Content.bundle.bin'
$ggpkOrig = Join-Path $cpDir 'original_index.bin'
$ggpkFile = Join-Path $clientDir 'Content.ggpk'
$needsCleanClientWarning = $false

if ((Test-Path -LiteralPath $steamOrig -PathType Leaf) -and (Test-Path -LiteralPath $steamIndex -PathType Leaf)) {
    $cpBak = Ensure-BackupDir $backupRoot 'content-patch'
    Copy-Item -LiteralPath $steamOrig -Destination (Join-Path $cpBak 'original_index.steam.bin') -Force
    Copy-Item -LiteralPath $steamOrig -Destination $steamIndex -Force
    Write-Host '  [restored] Client\Bundles2\_.index.bin from original_index.steam.bin backup' -ForegroundColor Green
    $null = Remove-IfExists $localExileBundleDir 'Client\Bundles2\LocalExile\'
} elseif ((Test-Path -LiteralPath $localExileBundleFile -PathType Leaf) -or ((Test-Path -LiteralPath $ggpkOrig -PathType Leaf) -and (Test-Path -LiteralPath $ggpkFile -PathType Leaf))) {
    $needsCleanClientWarning = $true
    if (Test-Path -LiteralPath $ggpkOrig -PathType Leaf) {
        $cpBak = Ensure-BackupDir $backupRoot 'content-patch'
        Copy-Item -LiteralPath $ggpkOrig -Destination (Join-Path $cpBak 'original_index.bin') -Force
    }
    Write-Host '  [warning] Client\ has EX-citing ContentPatch edits that cannot be auto-restored.' -ForegroundColor Yellow
} else {
    Write-Host '  [ok] No EX-citing ContentPatch client edits detected.' -ForegroundColor Gray
}

$null = Remove-IfExists (Join-Path $clientDir 'Game.patched.exe') 'Client\Game.patched.exe'
$null = Remove-IfExists (Join-Path $clientDir 'Game.patched.nohooks.exe') 'Client\Game.patched.nohooks.exe'

Write-Host ''
Write-Host '2) Removing old EX-citing server databases (characters & saves untouched)...' -ForegroundColor Cyan
$dataDir = Join-Path $TargetDir 'data'
foreach ($f in @('world.db', 'world.db-wal', 'world.db-shm', 'client.db', 'client.db-wal', 'client.db-shm', 'extract-stamps.json')) {
    $null = Remove-IfExists (Join-Path $dataDir $f) "data\$f"
}
if (Test-Path -LiteralPath $cpDir) {
    if (Test-Path -LiteralPath $ggpkOrig -PathType Leaf) {
        $cpBak = Ensure-BackupDir $backupRoot 'content-patch'
        $bakGgpk = Join-Path $cpBak 'original_index.bin'
        if (-not (Test-Path -LiteralPath $bakGgpk -PathType Leaf)) {
            Copy-Item -LiteralPath $ggpkOrig -Destination $bakGgpk -Force
        }
    }
    $null = Remove-IfExists $cpDir 'data\content-patch\'
}

Write-Host ''
Write-Host '3) Removing old LootSloot mods and stale LECE merged cache...' -ForegroundColor Cyan
foreach ($id in $ourIds) {
    $srvModDir = Join-Path $TargetDir "Mods\Binaries\$id"
    $srvSettings = Join-Path $srvModDir 'settings.json'
    if (Test-Path -LiteralPath $srvSettings -PathType Leaf) {
        $sb = Ensure-BackupDir $backupRoot 'settings'
        Copy-Item -LiteralPath $srvSettings -Destination (Join-Path $sb "$id.server.settings.json") -Force
    }
    $null = Remove-IfExists $srvModDir "Mods\Binaries\$id\"
    $null = Remove-IfExists (Join-Path $TargetDir "Mods\Source\$id") "Mods\Source\$id\"

    $cliModDir = Join-Path $clientDir "Mods\$id"
    $cliSettings = Join-Path $cliModDir 'settings.json'
    if (Test-Path -LiteralPath $cliSettings -PathType Leaf) {
        $cb = Ensure-BackupDir $backupRoot 'settings'
        Copy-Item -LiteralPath $cliSettings -Destination (Join-Path $cb "$id.client.settings.json") -Force
    }
    $null = Remove-IfExists $cliModDir "Client\Mods\$id\"
}

$clientModsRoot = Join-Path $clientDir 'Mods'
$null = Remove-IfExists (Join-Path $clientModsRoot '.merged-cache') 'Client\Mods\.merged-cache\'
$null = Remove-IfExists (Join-Path $clientModsRoot '.nativemods-ledger.json') 'Client\Mods\.nativemods-ledger.json'

$clientStatePath = Join-Path $clientModsRoot '.client-mod-state.json'
if (Test-Path -LiteralPath $clientStatePath -PathType Leaf) {
    try {
        $parsed = Get-Content -LiteralPath $clientStatePath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $parsed) {
            $kept = [ordered]@{}
            foreach ($prop in $parsed.PSObject.Properties) {
                if ($ourIds -notcontains $prop.Name) {
                    $kept[$prop.Name] = $prop.Value
                }
            }
            $jsonOut = ($kept | ConvertTo-Json -Depth 4)
            [IO.File]::WriteAllText($clientStatePath, $jsonOut + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding $false))
            Write-Host '  [updated] Client\Mods\.client-mod-state.json (third-party entries kept)' -ForegroundColor Gray
        }
    } catch {
        Write-Host "  [warning] Could not update Client\Mods\.client-mod-state.json: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

Write-Host ''
Write-Host '4) Clearing stale Gateway logs...' -ForegroundColor Cyan
$null = Remove-IfExists (Join-Path $TargetDir 'logs\live-gateway.log') 'logs\live-gateway.log'
$null = Remove-IfExists (Join-Path $TargetDir 'logs\live-gateway.err') 'logs\live-gateway.err'

Write-Host ''
Write-Host '====================================================================' -ForegroundColor Green
Write-Host '  Cleanup complete!' -ForegroundColor Green
Write-Host '====================================================================' -ForegroundColor Green
if (Test-Path -LiteralPath $backupRoot -PathType Container) {
    Write-Host "Backups saved in: $backupRoot" -ForegroundColor Gray
}
if ($needsCleanClientWarning) {
    Write-Host ''
    Write-Host 'IMPORTANT - Clean PoE Client Needed:' -ForegroundColor Yellow
    Write-Host '  Your Client\ still has old ContentPatch modifications baked into its' -ForegroundColor Yellow
    Write-Host '  archives without an original Steam index backup. Open Waypoint ->' -ForegroundColor Yellow
    Write-Host '  Game client and switch to / download a clean unpatched 3.29.3d' -ForegroundColor Yellow
    Write-Host '  client (otherwise LECE will hit a HASH32 collision when merging mods).' -ForegroundColor Yellow
}
Write-Host ''
Write-Host 'Next steps in Waypoint:' -ForegroundColor White
Write-Host '  1. Make sure LECE (LocalExile Client Extender) is enabled in Settings.'
Write-Host '  2. Mods -> Browse -> (three-dot menu) -> Add repository:'
Write-Host '     https://github.com/marshmellion/EXile-Mods-Repository'
Write-Host '  3. Install the mods you want (v2.0.0 / v2.0.1 / v3.0.0).'
Write-Host '  4. Start the server (the first start will rebuild clean world.db/client.db'
Write-Host '     while keeping all your characters, accounts, and mod settings).'
exit 0
