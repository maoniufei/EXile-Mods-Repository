<#
.SYNOPSIS
  Writes mods.json, the index Waypoint's Browse panel reads, from every mods/<id>/mod.json.
.DESCRIPTION
  Run it from the repository root after adding or changing a mod, and commit mods.json with the change.
  -Check writes nothing and fails when mods.json is not what the mods say (the pull request check runs it).
  It also checks every mod's folder against AGENTS.md: the id is the folder's lower-case name, mod.json and README.md are
  there, the mod has scripts or one project, and no built files are committed.
  Runs on Windows PowerShell 5.1 and PowerShell 7; the JSON is written by hand so both write the same bytes.
#>
param([switch]$Check, [string]$Author = 'marshmellion')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$index = Join-Path $root 'mods.json'
$problems = New-Object System.Collections.Generic.List[string]

function Quote([string]$text) {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    foreach ($c in $text.ToCharArray()) {
        switch ($c) {
            '"' { [void]$sb.Append('\"') }
            '\' { [void]$sb.Append('\\') }
            "`n" { [void]$sb.Append('\n') }
            "`r" { [void]$sb.Append('\r') }
            "`t" { [void]$sb.Append('\t') }
            default { if ([int]$c -lt 32) { [void]$sb.Append(('\u{0:x4}' -f [int]$c)) } else { [void]$sb.Append($c) } }
        }
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Text($manifest, [string]$name, [string]$fallback) {
    $property = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
    if ($null -eq $property -or $null -eq $property.Value) { return $fallback }
    return [string]$property.Value
}

function Prop($obj, [string]$name) {
    if ($null -eq $obj) { return $null }
    return ($obj.PSObject.Properties | Where-Object { $_.Name -ieq $name } | Select-Object -First 1)
}

function QuoteStringArray($values) {
    $items = @($values | ForEach-Object { Quote ([string]$_) })
    return '[' + ($items -join ', ') + ']'
}

function QuoteRelations($prop) {
    if ($null -eq $prop -or $null -eq $prop.Value) { return $null }
    $items = @()
    foreach ($entry in @($prop.Value)) {
        if ($entry -is [string]) {
            if ($entry) { $items += ('{ "id": ' + (Quote $entry) + ' }') }
        } else {
            $id = Text $entry 'id' ''
            if (-not $id) { continue }
            $reason = Text $entry 'reason' ''
            if (-not $reason) { $reason = Text $entry 'note' '' }
            if ($reason) {
                $items += ('{ "id": ' + (Quote $id) + ', "reason": ' + (Quote $reason) + ' }')
            } else {
                $items += ('{ "id": ' + (Quote $id) + ' }')
            }
        }
    }
    if (-not $items.Count) { return $null }
    return '[' + ($items -join ', ') + ']'
}

$trackedModIds = $null
if ((Get-Command git -ErrorAction SilentlyContinue) -and (Test-Path -LiteralPath (Join-Path $root '.git'))) {
    $trackedModIds = @{}
    foreach ($p in (& git -C $root ls-files -- mods)) {
        if ($p -match '^mods/([^/]+)/') { $trackedModIds[$Matches[1]] = $true }
    }
}

$entries = @()
$folders = Get-ChildItem -LiteralPath (Join-Path $root 'mods') -Directory | Sort-Object Name
foreach ($folder in $folders) {
    $id = $folder.Name
    if ($null -ne $trackedModIds -and -not $trackedModIds.ContainsKey($id)) { continue }
    $where = "mods/$id"
    if ($id -cnotmatch '^[a-z0-9][a-z0-9_.-]{0,127}$') { $problems.Add("${where}: the folder name is the mod's id, in lower case"); continue }
    $manifestPath = Join-Path $folder.FullName 'mod.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { $problems.Add("${where}: mod.json is missing"); continue }
    if (-not (Test-Path -LiteralPath (Join-Path $folder.FullName 'README.md'))) { $problems.Add("${where}: README.md is missing") }
    try { $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $problems.Add("${where}/mod.json: $($_.Exception.Message)"); continue }
    $modAuthor = Text $manifest 'author' ''
    if ($Author -and ($modAuthor -ine $Author)) { continue }
    if ((Text $manifest 'id' $id) -cne $id) { $problems.Add("${where}/mod.json: id is not the folder's name") }
    $version = Text $manifest 'version' ''
    if ($version -notmatch '^\d+\.\d+\.\d+$') { $problems.Add("${where}/mod.json: version is not <major>.<minor>.<patch>") }

    $built = @(Get-ChildItem -LiteralPath $folder.FullName -Recurse -File | Where-Object { $_.Extension -in '.dll', '.pdb', '.exe', '.zip' -and $_.FullName -notmatch '[/\\](bin|obj)[/\\]' })
    if ($built.Count -and (Get-Command git -ErrorAction SilentlyContinue) -and (Test-Path -LiteralPath (Join-Path $root '.git'))) {
        $built = @($built | Where-Object {
            $rel = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
            & git -C $root check-ignore -q -- $rel
            $LASTEXITCODE -ne 0
        })
    }
    if ($built.Count) { $problems.Add("${where}: built files are committed ($($built.Name -join ', ')); they reach players through releases") }
    $projects = @(Get-ChildItem -LiteralPath $folder.FullName -Filter '*.csproj' -File)
    $scripts = @(Get-ChildItem -LiteralPath $folder.FullName -Filter '*.cs' -File)
    if ($projects.Count -gt 1) { $problems.Add("${where}: more than one project") }
    if ($projects.Count -eq 1 -and $projects[0].BaseName.ToLowerInvariant() -cne $id) { $problems.Add("${where}: the project's name in lower case is not the id") }
    if (-not $projects.Count -and -not $scripts.Count) { $problems.Add("${where}: no scripts and no project") }

    $clients = @()
    $clientsProperty = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'compatibleClientVersions' } | Select-Object -First 1
    if ($clientsProperty -and $clientsProperty.Value) { $clients = @($clientsProperty.Value | ForEach-Object { [string]$_ }) }
    if (-not $clients.Count) { $problems.Add("${where}/mod.json: compatibleClientVersions names no LocalExile version") }
    foreach ($client in $clients) {
        if ($client -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { $problems.Add("${where}/mod.json: compatibleClientVersions holds '$client', not a LocalExile version such as 0.2.0-beta") }
    }

    # As the Gateway reads them: the value a string, the two folders in that case (a Linux server finds no other).
    $leaguesProperty = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'leagues' } | Select-Object -First 1
    $leagues = 'all'
    if ($leaguesProperty -and $leaguesProperty.Value -is [string]) { $leagues = $leaguesProperty.Value }
    if ($leaguesProperty -and $leagues -cne $leaguesProperty.Value -or $leagues -cnotin 'all', 'listed') { $problems.Add("${where}/mod.json: leagues is not ""all"" or ""listed"""); $leagues = 'all' }
    Get-ChildItem -LiteralPath $folder.FullName -Directory | Where-Object { $_.Name -in 'Leagues', 'sql' -and $_.Name -cnotin 'Leagues', 'sql' } |
        ForEach-Object { $problems.Add("${where}: the folder $($_.Name) is named Leagues or sql, in that case") }

    $depends = @()
    $dependsProperty = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'depends' } | Select-Object -First 1
    if ($dependsProperty -and $dependsProperty.Value) { $depends = @($dependsProperty.Value | ForEach-Object { [string]$_ }) }

    $fields = [ordered]@{
        id          = Quote $id
        name        = Quote (Text $manifest 'name' $id)
        description = Quote (Text $manifest 'description' '')
        author      = Quote (Text $manifest 'author' '')
        version     = Quote $version
        compatibleClientVersions = '[' + (($clients | ForEach-Object { Quote $_ }) -join ', ') + ']'
        kind        = Quote ((Text $manifest 'kind' 'feature').ToLowerInvariant())
        type        = Quote ($(if ($projects.Count) { 'project' } else { 'script' }))
        path        = Quote $where
        depends     = '[' + (($depends | ForEach-Object { Quote $_ }) -join ', ') + ']'
        leagues     = Quote $leagues
        settings    = $(if (Test-Path -LiteralPath (Join-Path $folder.FullName 'settings.json')) { 'true' } else { 'false' })
    }

    $ncProp = Prop $manifest 'nativeClient'
    if ($ncProp -and $ncProp.Value) {
        $nc = $ncProp.Value
        $ncReqProp = Prop $nc 'required'
        $ncReq = if ($ncReqProp -and $ncReqProp.Value -eq $true) { 'true' } else { 'false' }
        $ncParts = @('"required": ' + $ncReq)
        $ncAsm = (Text $nc 'assembly' '').Trim()
        if ($ncAsm) { $ncParts += ('"assembly": ' + (Quote $ncAsm)) }
        $ncSdk = (Text $nc 'sdkVersionRange' '').Trim()
        if ($ncSdk) { $ncParts += ('"sdkVersionRange": ' + (Quote $ncSdk)) }
        $ncBuildsProp = Prop $nc 'supportedBuilds'
        if ($ncBuildsProp -and $ncBuildsProp.Value) {
            $ncBuilds = @($ncBuildsProp.Value | ForEach-Object { [string]$_ } | Where-Object { $_ })
            if ($ncBuilds.Count) { $ncParts += ('"supportedBuilds": ' + (QuoteStringArray $ncBuilds)) }
        }
        $ncDpProp = Prop $nc 'datPatches'
        $ncDpCount = if ($ncDpProp -and $ncDpProp.Value) { @($ncDpProp.Value).Count } else { 0 }
        if ($ncDpCount -gt 0) { $ncParts += ('"datPatchesCount": ' + $ncDpCount) }
        $ncRepProp = Prop $nc 'replaces'
        $ncRepCount = if ($ncRepProp -and $ncRepProp.Value) { @($ncRepProp.Value).Count } else { 0 }
        if ($ncRepCount -gt 0) { $ncParts += ('"replacesCount": ' + $ncRepCount) }
        $fields['nativeClient'] = '{ ' + ($ncParts -join ', ') + ' }'
    }

    $depReasonsProp = Prop $manifest 'dependencyReasons'
    if ($depReasonsProp -and $depReasonsProp.Value -is [PSCustomObject]) {
        $pairs = @()
        foreach ($p in $depReasonsProp.Value.PSObject.Properties) {
            if ($p.Name -and $p.Value -is [string] -and $p.Value) {
                $pairs += ((Quote $p.Name) + ': ' + (Quote ([string]$p.Value)))
            }
        }
        if ($pairs.Count) { $fields['dependencyReasons'] = '{ ' + ($pairs -join ', ') + ' }' }
    }

    $recJson = QuoteRelations (Prop $manifest 'recommended')
    if (-not $recJson) { $recJson = QuoteRelations (Prop $manifest 'optionalDepends') }
    if ($recJson) { $fields['recommended'] = $recJson }

    $incJson = QuoteRelations (Prop $manifest 'incompatibleWith')
    if ($incJson) { $fields['incompatibleWith'] = $incJson }

    $ovlJson = QuoteRelations (Prop $manifest 'overlapsWith')
    if ($ovlJson) { $fields['overlapsWith'] = $ovlJson }

    $cmdsProp = Prop $manifest 'commands'
    if ($cmdsProp -and $cmdsProp.Value) {
        $cmdItems = @()
        foreach ($entry in @($cmdsProp.Value)) {
            if ($entry -is [string]) {
                $c = $entry.Trim()
                if ($c) { $cmdItems += ('{ "command": ' + (Quote $c) + ' }') }
            } else {
                $c = (Text $entry 'command' '').Trim()
                if (-not $c) { continue }
                $d = (Text $entry 'description' '').Trim()
                $cat = (Text $entry 'category' '').Trim()
                $scp = (Text $entry 'scope' '').Trim()
                $parts = @('"command": ' + (Quote $c))
                if ($d) { $parts += ('"description": ' + (Quote $d)) }
                if ($cat) { $parts += ('"category": ' + (Quote $cat)) }
                if ($scp) { $parts += ('"scope": ' + (Quote $scp)) }
                $cmdItems += ('{ ' + ($parts -join ', ') + ' }')
            }
        }
        if ($cmdItems.Count) { $fields['commands'] = '[' + ($cmdItems -join ', ') + ']' }
    }

    $entries += '    { ' + (($fields.Keys | ForEach-Object { "$(Quote $_): $($fields[$_])" }) -join ', ') + ' }'
}

if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "error: $_" }
    exit 1
}

$json = "{`n  `"version`": 1,`n  `"mods`": [`n" + ($entries -join ",`n") + "`n  ]`n}`n"
if ($Check) {
    $current = if (Test-Path -LiteralPath $index) { [IO.File]::ReadAllText($index).Replace("`r`n", "`n") } else { '' }
    if ($current -cne $json) {
        Write-Host 'error: mods.json is out of date: run tools/build-index.ps1 and commit mods.json'
        exit 1
    }
    Write-Host "mods.json is current ($($entries.Count) mods)"
    exit 0
}
[IO.File]::WriteAllText($index, $json, (New-Object System.Text.UTF8Encoding $false))
Write-Host "wrote mods.json ($($entries.Count) mods)"
