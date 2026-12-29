#requires -Version 7.0
# Builds the mod offline against the installed game and stages it in staging/ (never the Mods folder).
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$GamePath,
    [string]$HarmonyPath,
    # Mod Settings (eMka) Scripts folder, for the optional settings page; skipped when absent.
    [string]$ModSettingsPath,
    # Built Beaver Library (BeaverLibrary.dll) to check the Knowledge tab's reflected API against; skipped when absent.
    [string]$BeaverLibraryPath,
    # Diagnostic build (state-change counter). For tests only, never for release.
    [switch]$Probe
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'TimberbornSettlementStats.csproj'
$game = (Resolve-Path -LiteralPath $GamePath).Path
$managed = (Resolve-Path -LiteralPath (Join-Path $game 'Timberborn_Data/Managed')).Path
$gameVersion = (Get-Content -LiteralPath (Join-Path $game 'Timberborn_Data/StreamingAssets/VersionNumbers.json') -Raw | ConvertFrom-Json).CurrentVersion
if (!$HarmonyPath) {
    $HarmonyPath = Join-Path (Split-Path -Parent (Split-Path -Parent $game)) 'workshop/content/1062090/3284904751'
}
$harmony = (Resolve-Path -LiteralPath $HarmonyPath).Path
$harmonyManifest = Get-Content -LiteralPath (Join-Path $harmony 'manifest.json') -Raw | ConvertFrom-Json
if ($harmonyManifest.Id -ne 'Harmony' -or [version]$harmonyManifest.Version -lt [version]'2.4.1') {
    throw 'Build requires Harmony 2.4.1 or later.'
}

$run = Join-Path $root ".build/$([guid]::NewGuid().ToString('N'))"
$compiled = Join-Path $run 'compiled'
$nugetConfig = Join-Path $run 'NuGet.Config'
$null = New-Item -ItemType Directory -Path $run
Set-Content -LiteralPath $nugetConfig -Encoding utf8 -Value '<configuration><packageSources><clear /></packageSources></configuration>'
$dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop).Source
$projectArgs = @($project, '--artifacts-path', (Join-Path $run 'dotnet'), "-p:TimberbornManagedDirectory=$managed", "-p:TimberbornHarmonyDirectory=$harmony")
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& $dotnet restore @projectArgs --configfile $nugetConfig -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw "Offline restore failed ($LASTEXITCODE)" }
# Assigned inside the if: `$x = if (...) { @('a') }` unrolls to a string, which splats as characters.
$probeArgs = @()
if ($Probe) { $probeArgs = @('-p:StateChangeProbe=true') }
& $dotnet build @projectArgs @probeArgs --no-restore --configuration Release --output $compiled
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }

# Optional Mod Settings page (separate assembly, shipped as .bin; see OptionalModSettings).
if (!$ModSettingsPath) {
    $ModSettingsPath = Join-Path (Split-Path -Parent (Split-Path -Parent $game)) 'workshop/content/1062090/3283831040/version-1.1/Scripts'
}
$optionalBin = $null
if (Test-Path -LiteralPath (Join-Path $ModSettingsPath 'ModSettings.Core.dll')) {
    $optionalProject = Join-Path $root 'optional/TimberbornSettlementStats.ModSettings.csproj'
    $optionalCompiled = Join-Path $run 'optional'
    $optionalArgs = @($optionalProject, '--artifacts-path', (Join-Path $run 'dotnet-optional'), "-p:TimberbornManagedDirectory=$managed",
        "-p:ModSettingsDirectory=$((Resolve-Path -LiteralPath $ModSettingsPath).Path)", "-p:SettlementStatsAssembly=$(Join-Path $compiled 'TimberbornSettlementStats.dll')")
    & $dotnet restore @optionalArgs --configfile $nugetConfig -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw "Optional restore failed ($LASTEXITCODE)" }
    & $dotnet build @optionalArgs --no-restore --configuration Release --output $optionalCompiled
    if ($LASTEXITCODE -ne 0) { throw "Optional build failed ($LASTEXITCODE)" }
    $optionalBin = Join-Path $optionalCompiled 'TimberbornSettlementStats.ModSettings.dll'
}
else {
    Write-Warning "Mod Settings not found at $ModSettingsPath; package built without its settings page."
}

# Package layout: DLL + manifest + Localizations + KeyBindings at the mod root.
$staging = Join-Path $root 'staging'
$package = Join-Path $staging 'TimberbornSettlementStats'
if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package -Recurse -Force }
$null = New-Item -ItemType Directory -Path $package
Copy-Item -Path (Join-Path $root 'mod/*') -Destination $package -Recurse
$dll = Join-Path $package 'TimberbornSettlementStats.dll'
Copy-Item -LiteralPath (Join-Path $compiled 'TimberbornSettlementStats.dll') -Destination $dll
if ($optionalBin) { Copy-Item -LiteralPath $optionalBin -Destination (Join-Path $package 'TimberbornSettlementStats.ModSettings.bin') }
if (Get-ChildItem -LiteralPath $package -Recurse -Filter '*.dll' | Where-Object Name -ne 'TimberbornSettlementStats.dll') {
    throw 'Only TimberbornSettlementStats.dll may be a .dll: the game scans every .dll (optional parts ship as .bin).'
}

# Offline checks.
# Byte search (Latin1 keeps bytes 1:1): a #US literal is UTF-16 and may start at an odd offset.
$probeInDll = [System.Text.Encoding]::Latin1.GetString([System.IO.File]::ReadAllBytes($dll)).Contains([System.Text.Encoding]::Latin1.GetString([System.Text.Encoding]::Unicode.GetBytes('state-change probe')))
if ($probeInDll -ne [bool]$Probe) { throw "state-change probe presence in the DLL ($probeInDll) does not match -Probe ($([bool]$Probe))." }
$manifest = Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($key in 'Name', 'Version', 'Id', 'MinimumGameVersion', 'Description', 'RequiredMods', 'OptionalMods') {
    if (-not $manifest.Contains($key)) { throw "Missing manifest field: $key" }
}
$assemblyName = [Reflection.AssemblyName]::GetAssemblyName($dll)
if ([version]$manifest.Version -ne $assemblyName.Version) { throw 'Assembly and manifest versions differ.' }
if ([version]$gameVersion -lt [version]$manifest.MinimumGameVersion) { throw "Installed game $gameVersion is older than MinimumGameVersion." }
$null = Get-Content -LiteralPath (Join-Path $package 'KeyBindings/SettlementPanel/KeyBinding.SettlementStatsGoodFlowTab.blueprint.json') -Raw | ConvertFrom-Json
$icon = [IO.File]::ReadAllBytes((Join-Path $package 'Sprites/BatchControl/SettlementStatsGoodFlow.png'))
if ($icon.Length -lt 24 -or [Text.Encoding]::ASCII.GetString($icon, 1, 3) -ne 'PNG' -or
    [BitConverter]::ToInt32([byte[]]($icon[19..16]), 0) -ne 64) { throw 'Tab icon is not a 64x64 PNG.' }
$null = Get-Content -LiteralPath (Join-Path $package 'Sprites/BatchControl/SettlementStatsGoodFlow.png.meta.json') -Raw | ConvertFrom-Json
$powerBinding = (Get-Content -LiteralPath (Join-Path $package 'KeyBindings/SettlementPanel/KeyBinding.PowerStatsTab.blueprint.json') -Raw | ConvertFrom-Json).KeyBindingSpec
$powerIcon = [IO.File]::ReadAllBytes((Join-Path $package 'Sprites/BatchControl/PowerStats.png'))
if ($powerIcon.Length -lt 24 -or [Text.Encoding]::ASCII.GetString($powerIcon, 1, 3) -ne 'PNG' -or
    [BitConverter]::ToInt32([byte[]]($powerIcon[19..16]), 0) -ne 64) { throw 'Power tab icon is not a 64x64 PNG.' }
$null = Get-Content -LiteralPath (Join-Path $package 'Sprites/BatchControl/PowerStats.png.meta.json') -Raw | ConvertFrom-Json
$knowledgeBinding = (Get-Content -LiteralPath (Join-Path $package 'KeyBindings/SettlementPanel/KeyBinding.KnowledgeStatsTab.blueprint.json') -Raw | ConvertFrom-Json).KeyBindingSpec
$knowledgeIcon = [IO.File]::ReadAllBytes((Join-Path $package 'Sprites/BatchControl/KnowledgeStats.png'))
if ($knowledgeIcon.Length -lt 24 -or [Text.Encoding]::ASCII.GetString($knowledgeIcon, 1, 3) -ne 'PNG' -or
    [BitConverter]::ToInt32([byte[]]($knowledgeIcon[19..16]), 0) -ne 64) { throw 'Knowledge tab icon is not a 64x64 PNG.' }
$null = Get-Content -LiteralPath (Join-Path $package 'Sprites/BatchControl/KnowledgeStats.png.meta.json') -Raw | ConvertFrom-Json
$aoBinding = (Get-Content -LiteralPath (Join-Path $package 'KeyBindings/SettlementPanel/KeyBinding.AutomationOrganizerTab.blueprint.json') -Raw | ConvertFrom-Json).KeyBindingSpec
$null = Get-Content -LiteralPath (Join-Path $package 'Sprites/BatchControl/AutomationOrganizer.png.meta.json') -Raw | ConvertFrom-Json
# Regression: a BatchControlRow root must never be one of its own items' roots (the game
# adds item roots into the row root, which threw "Cannot insert element as its own child").
if (Select-String -Path (Join-Path $root 'src/*.cs') -Pattern 'new BatchControlRow\(\s*_?\w+\.Root') { throw 'A BatchControlRow reuses an item Root as its own root.' }
$loc = Import-Csv -LiteralPath (Join-Path $package 'Localizations/enUS.csv')
# Every literal key in the sources must exist; dynamic keys (enum names) are checked after loading.
$literalKeys = Select-String -Path (Join-Path $root 'src/*.cs') -Pattern '"((SettlementStats|PowerStats|AutomationOrganizer|KeyBinding)\.[A-Za-z]+)"' -AllMatches |
    ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -notmatch '\.$' } | Sort-Object -Unique
$locIds = @($loc | ForEach-Object ID)
foreach ($id in $literalKeys) {
    if ($id -notin $locIds) { throw "Missing localization key: $id" }
}
# the Spanish file has exactly the English keys.
$esIds = @(Import-Csv -LiteralPath (Join-Path $package 'Localizations/esES.csv') | ForEach-Object ID)
if (Compare-Object $locIds $esIds) { throw 'esES.csv and enUS.csv have different keys.' }

# Load the mod and the game assemblies into an isolated context: proves every referenced
# game type and Harmony patch target resolves against the installed game build.
$context = [System.Runtime.Loader.AssemblyLoadContext]::new('settlement-stats-check', $true)
$context.add_Resolving([Func[System.Runtime.Loader.AssemblyLoadContext, Reflection.AssemblyName, Reflection.Assembly]]{
    param($c, $n)
    foreach ($dir in @($managed, $harmony)) {
        $p = Join-Path $dir ($n.Name + '.dll')
        if (Test-Path -LiteralPath $p -PathType Leaf) { return $c.LoadFromAssemblyPath($p) }
    }
    return $null
})
# Returns the dependency path to the batch control box, or $null. Interfaces cannot be followed
# (their binding is not visible here), so only their names are checked: keep IContainer lookups for
# anything that may need the box (see AutomationOrganizerTab._container).
function Find-BoxDependency([Type]$start, [string[]]$forbidden = @('Timberborn.BatchControl.IBatchControlBox', 'Timberborn.BatchControl.BatchControlBox', 'Timberborn.BatchControl.BatchControlBoxTabController')) {
    $seen = [Collections.Generic.HashSet[Type]]::new()
    $queue = [Collections.Generic.Queue[object]]::new()
    $queue.Enqueue(@($start, $start.Name))
    while ($queue.Count -gt 0) {
        $type, $path = $queue.Dequeue()
        if (-not $seen.Add($type)) { continue }
        $ctors = $type.GetConstructors([Reflection.BindingFlags]'Public,NonPublic,Instance')
        foreach ($ctor in $ctors) {
            foreach ($p in $ctor.GetParameters()) {
                $t = $p.ParameterType
                while ($t.IsGenericType -and $t.GetGenericArguments().Count -eq 1) { $t = $t.GetGenericArguments()[0] }
                $step = "$path => $($t.Name)"
                if ($t.FullName -in $forbidden) { return $step }
                $asm = $t.Assembly.GetName().Name
                if ($t.IsClass -and -not $t.IsAbstract -and ($asm -like 'Timberborn.*' -or $asm -eq $modAssemblyName)) { $queue.Enqueue(@($t, $step)) }
            }
        }
    }
    return $null
}
$checks = 0
try {
    $mod = $context.LoadFromAssemblyPath($dll)
    # Patch targets are found by name (internal types), as the game would have this loaded.
    $null = $context.LoadFromAssemblyPath((Join-Path $managed 'Timberborn.GoodStatisticsBatchControl.dll'))
    $types = $mod.GetTypes()
    $checks++
    $flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
    foreach ($patch in $types | Where-Object { $_.Name -like '*Patch' }) {
        $targetMethod = $patch.GetMethod('TargetMethod', $flags)
        if ($targetMethod) {
            $original = @($targetMethod.Invoke($null, $null))
        } else {
            $attr = $patch.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'HarmonyPatch' } | Select-Object -First 1
            $target = $attr.ConstructorArguments[0].Value
            $original = @($target.GetMethods($flags) | Where-Object Name -eq $attr.ConstructorArguments[1].Value)
        }
        if ($original.Count -ne 1 -or $null -eq $original[0]) { throw "Patch $($patch.Name): expected exactly one target method." }
        # A prefix-only patch (lost inputs) has no Postfix: nothing more to check on it.
        $postfix = $patch.GetMethod('Postfix', $flags)
        $names = @($original[0].GetParameters() | ForEach-Object Name)
        foreach ($p in $(if ($postfix) { $postfix.GetParameters() })) {
            if ($p.Name -eq '__result') {
                $resultType = if ($p.ParameterType.IsByRef) { $p.ParameterType.GetElementType() } else { $p.ParameterType }
                if (-not $resultType.IsAssignableFrom($original[0].ReturnType)) { throw "Patch $($patch.Name): __result type mismatch." }
            } elseif ($p.Name -eq '__instance') {
                if (-not $p.ParameterType.IsAssignableFrom($original[0].DeclaringType)) { throw "Patch $($patch.Name): __instance type mismatch." }
            } elseif ($p.Name -notin $names) {
                throw "Patch $($patch.Name): parameter $($p.Name) not on original."
            }
        }
        $checks++
    }

    # Aggregator logic (pure, no game state).
    $agg = [Activator]::CreateInstance($mod.GetType('TimberbornSettlementStats.GoodFlowAggregator', $true))
    $add = $agg.GetType().GetMethod('Add')
    $null = $add.Invoke($agg, @('Log', 'Small Warehouse', $true, $true, 30, 100, 5))
    $null = $add.Invoke($agg, @('Log', 'Small Warehouse', $true, $true, 10, 100, 0))
    $null = $add.Invoke($agg, @('Log', 'Lumber Mill', $true, $false, 4, 10, 2))
    $null = $add.Invoke($agg, @('Plank', 'Lumber Mill', $false, $true, 6, 10, 0))
    $null = $add.Invoke($agg, @('Plank', 'Ruin', $false, $false, 0, 0, 0))
    $null = $add.Invoke($agg, @('Plank', 'Old Stock', $false, $false, 3, 0, 0))
    # A warehouse set to Plank reports Log capacity 0 (LimitedAmount). It must not count for Log.
    $null = $add.Invoke($agg, @('Log', 'Large Warehouse', $true, $true, 0, 0, 0))
    $null = $add.Invoke($agg, @('Plank', 'Large Warehouse', $true, $true, 0, 300, 0))
    $built = $agg.GetType().GetMethod('Build').Invoke($agg, @($null))
    if ($built.Count -ne 2) { throw 'Aggregator: expected two goods.' }
    $log = $built[0]
    if ($log.GoodId -ne 'Log' -or $log.Stock -ne 44 -or $log.Capacity -ne 210 -or $log.Incoming -ne 7 -or $log.Entries.Count -ne 2 -or
        $log.Entries[0].Building -ne 'Small Warehouse' -or $log.Entries[0].Buildings -ne 2 -or $log.Entries[0].Role.ToString() -ne 'Stores' -or
        $log.Entries[1].Role.ToString() -ne 'Consumes' -or $log.MaxEntryStockOrCapacity -ne 200) { throw 'Aggregator: wrong Log summary.' }
    $plank = $built[1]
    if ($plank.Entries.Count -ne 3 -or $plank.Entries[0].Role.ToString() -ne 'Stores' -or $plank.Entries[0].Building -ne 'Old Stock' -or
        $plank.Entries[1].Building -ne 'Large Warehouse' -or $plank.Entries[1].Capacity -ne 300 -or
        $plank.Entries[2].Role.ToString() -ne 'Supplies') { throw 'Aggregator: idle building kept, stray stock lost or chosen-good storage missing.' }
    $checks++
    $matches = $agg.GetType().GetMethod('MatchesFilter')
    if (-not $matches.Invoke($null, @('', 'Log', 'Logs')) -or -not $matches.Invoke($null, @(' pla ', 'Plank', 'Planks')) -or
        $matches.Invoke($null, @('berry', 'Plank', 'Planks')) -or -not $matches.Invoke($null, @('plank', 'Plank', $null))) { throw 'MatchesFilter wrong.' }
    $bar = $agg.GetType().GetMethod('BarPercent')
    if ($bar.Invoke($null, @(5, 10)) -ne 50 -or $bar.Invoke($null, @(20, 10)) -ne 100 -or $bar.Invoke($null, @(5, 0)) -ne 0) { throw 'BarPercent wrong.' }
    $checks++
    $threw = $false
    try { $null = $add.Invoke($agg, @('', 'x', $true, $true, 1, 1, 0)) } catch { $threw = $true }
    if (-not $threw) { throw 'Aggregator accepted an empty good id.' }
    $checks++
    # Recipe index for tooltips.
    $indexType = $mod.GetType('TimberbornSettlementStats.RecipeIndex', $true)
    $infoType = $mod.GetType('TimberbornSettlementStats.RecipeInfo', $true)
    $kv = [Collections.Generic.KeyValuePair[string,int]]
    function New-Recipe($name, $hours, $building, $inputs, $outputs, $fuel) {
        $r = [Activator]::CreateInstance($infoType); $r.Name = $name; $r.CycleHours = [single]$hours; $r.Buildings.Add($building)
        foreach ($i in $inputs) { $r.Inputs.Add($kv::new($i[0], $i[1])) }
        foreach ($o in $outputs) { $r.Outputs.Add($kv::new($o[0], $o[1])) }
        if ($fuel) { $r.Fuel = $fuel; $r.CyclesFuelLasts = 4 }
        return $r
    }
    $index = [Activator]::CreateInstance($indexType)
    $index.Add((New-Recipe 'Planks' 1.3 'Lumber Mill' @(,@('Log', 1)) @(,@('Plank', 1)) $null))
    $index.Add((New-Recipe 'Gears' 3 'Gear Workshop' @(,@('Plank', 1)) @(,@('Gear', 1)) $null))
    $index.Add((New-Recipe 'Metal' 4 'Smelter' @(,@('ScrapMetal', 1)) @(,@('MetalBlock', 1)) 'Log'))
    if ($index.Count -ne 3 -or $index.Producing('Plank').Count -ne 1 -or $index.Consuming('Plank').Count -ne 1 -or
        $index.Consuming('Log').Count -ne 2 -or $index.Producing('Log').Count -ne 0) { throw 'RecipeIndex: wrong links (fuel must count as use).' }
    $names = [Func[string,string]]{ param($id) "<$id>" }
    $text = $index.Describe('Plank', $names, 'Produced by:', 'Used by:', 'none', 'fuel')
    if ($text -ne "Produced by:`n  Lumber Mill: 1 <Log> -> 1 <Plank> (1.3 h)`nUsed by:`n  Gear Workshop: 1 <Plank> -> 1 <Gear> (3 h)") { throw "RecipeIndex text: $text" }
    if ($index.Describe('Water', $names, 'P', 'U', 'none', 'fuel') -ne 'none') { throw 'RecipeIndex: unknown good must say none.' }
    if ($index.Describe('Log', $names, 'P', 'U', 'none', 'fuel') -notmatch 'fuel <Log> \(1/4\)') { throw 'RecipeIndex: fuel line missing.' }
    $checks++

    # Goods filter book. Regression: items were dropped while their row was not yet
    # attached (game attaches rows lazily), and the id was matched instead of the shown name.
    $bookType = $mod.GetType('TimberbornSettlementStats.GoodFilterBook`1', $true).MakeGenericType([string])
    $book = [Activator]::CreateInstance($bookType)
    $ownerA = [object]::new(); $ownerB = [object]::new(); $ownerC = [object]::new()
    $idle = [Func[bool]]{ $true }; $busy = [Func[bool]]{ $false }
    # Two districts, same goods, plus a localized name that differs from the id.
    $book.AddItem('d1-log', $ownerA, 'Log', 'Materials', 'Troncos', $busy)
    $book.AddItem('d1-plank', $ownerA, 'Plank', 'Materials', 'Tablones', $idle)
    $book.AddItem('d1-berry', $ownerB, 'Berries', 'Food', 'Bayas', $busy)
    $book.AddGroup('d1-materials', $ownerA, 'Materials'); $book.AddGroup('d1-food', $ownerB, 'Food')
    $book.AddItem('d2-log', $ownerC, 'Log', 'Materials', 'Troncos', $busy)
    $book.AddGroup('d2-materials', $ownerC, 'Materials')
    # Items are registered before the game puts them in their group (owner unknown, null);
    # the owner is resolved at apply time. Before the fix every group was hidden.
    $book.AddItem('d3-log', $null, 'Log', 'Materials', 'Troncos', $busy)
    $ownerD3 = [object]::new()
    $book.AddGroup('d3-materials', $ownerD3, 'Materials')
    $ownerOf = [Func[string,object]]{ param($e) if ($e -eq 'd3-log') { $ownerD3 } else { $null } }
    $seen = [Collections.Generic.Dictionary[string,bool]]::new()
    $record = [Action[string,bool]]{ param($e, $v) $seen[$e] = $v }
    function Assert-Visible([string]$label, [string[]]$expected) {
        $seen.Clear(); $book.Apply($record, $ownerOf)
        if ($seen.Count -ne 9) { throw "GoodFilterBook ($label): $($seen.Count) of 9 elements got a decision." }
        $actual = @($seen.Keys | Where-Object { $seen[$_] } | Sort-Object)
        if (Compare-Object @($expected | Sort-Object) $actual) { throw "GoodFilterBook ($label): visible = $($actual -join ',')" }
    }
    Assert-Visible 'no filter' @('d1-log','d1-plank','d1-berry','d1-materials','d1-food','d2-log','d2-materials','d3-log','d3-materials')
    $book.SetText('tron')
    Assert-Visible 'name' @('d1-log','d1-materials','d2-log','d2-materials','d3-log','d3-materials')
    $book.SetText('log')
    Assert-Visible 'id is not the shown name' @()
    $book.SetText(''); $book.SetHideIdle($true)
    Assert-Visible 'hide idle' @('d1-log','d1-berry','d1-materials','d1-food','d2-log','d2-materials','d3-log','d3-materials')
    # The Food button shows only Food; no Materials good may stay visible.
    $book.SetHideIdle($false); $book.SelectGroup('Food')
    Assert-Visible 'only Food' @('d1-berry','d1-food')
    $book.SelectGroup('Materials')
    Assert-Visible 'only Materials' @('d1-log','d1-plank','d1-materials','d2-log','d2-materials','d3-log','d3-materials')
    $book.SelectGroup('Materials')
    Assert-Visible 'same button again shows all' @('d1-log','d1-plank','d1-berry','d1-materials','d1-food','d2-log','d2-materials','d3-log','d3-materials')
    $book.SelectGroup('Food')
    $book.ClearElements()
    if ($book.ItemCount -ne 0 -or -not $book.IsGroupHidden('Materials')) { throw 'GoodFilterBook: rebuild lost filter choices or kept old elements.' }
    $checks++

    # Performance summary percentiles (nearest rank).
    $perf = $mod.GetType('TimberbornSettlementStats.Perf', $true)
    $values = [Collections.Generic.List[double]]@(5, 1, 4, 2, 3, 10, 6, 7, 9, 8)
    if ($perf.GetMethod('Percentile').Invoke($null, @($values, [double]50)) -ne 5 -or $perf.GetMethod('Percentile').Invoke($null, @($values, [double]95)) -ne 10) { throw 'Perf percentile.' }
    if ($perf.GetMethod('Start').Invoke($null, @()) -ne 0) { throw 'Perf must record nothing while disabled.' }
    $checks++

    # One visibility rule per row; Population sections search and sort.
    $rowShown = $mod.GetType('TimberbornSettlementStats.GroupCollapse', $true).GetMethod('RowShown')
    foreach ($case in @(@($true, $true, $false, $true), @($true, $true, $true, $false), @($true, $false, $false, $false), @($false, $true, $false, $false))) {
        if ($rowShown.Invoke($null, @($case[0], $case[1], $case[2])) -ne $case[3]) { throw "RowShown $($case -join ',')." }
    }
    $sections = $mod.GetType('TimberbornSettlementStats.PopulationSections', $true)
    $popKey = $mod.GetType('TimberbornSettlementStats.PopulationSortKey', $true)
    if (-not $sections.GetMethod('Matches').Invoke($null, @('well', 'Wellbeing')) -or $sections.GetMethod('Matches').Invoke($null, @('homes', 'Wellbeing'))) { throw 'Population search.' }
    $titles = [Collections.Generic.List[string]]@('Population', 'Wellbeing', 'Homes')
    $popOrder = { param($k, $d) (@($sections.GetMethod('Order').Invoke($null, @($titles, [Enum]::Parse($popKey, $k), $d)) | ForEach-Object { $titles[$_] }) -join ',') }
    if ((& $popOrder 'Name' $false) -ne 'Homes,Population,Wellbeing') { throw "Population name sort: $(& $popOrder 'Name' $false)" }
    if ((& $popOrder 'Default' $true) -ne 'Homes,Wellbeing,Population') { throw "Population default desc: $(& $popOrder 'Default' $true)" }
    $checks++

    # Good flow sort by the numbers of its title line; ties by name.
    $rowType = $mod.GetType('TimberbornSettlementStats.GoodFlowSortRow', $true)
    $flowKey = $mod.GetType('TimberbornSettlementStats.GoodFlowSortKey', $true)
    $rows = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($rowType))
    foreach ($r in @(@('Planks', 50, 10), @('Berries', 900, 10), @('Logs', 300, 400))) {
        $row = [Activator]::CreateInstance($rowType); $row.Name = $r[0]; $row.InBuildings = $r[1]; $row.Stockpiled = $r[2]; $rows.Add($row)
    }
    function Get-FlowOrder($key, $desc) { @($rowType.GetMethod('Order').Invoke($null, @($rows, [Enum]::Parse($flowKey, $key), $desc)) | ForEach-Object { $rows[$_].Name }) -join ',' }
    if ((Get-FlowOrder 'Name' $false) -ne 'Berries,Logs,Planks') { throw "Flow name: $(Get-FlowOrder 'Name' $false)" }
    if ((Get-FlowOrder 'InBuildings' $true) -ne 'Berries,Logs,Planks') { throw "Flow in buildings desc: $(Get-FlowOrder 'InBuildings' $true)" }
    if ((Get-FlowOrder 'Stockpiled' $false) -ne 'Berries,Planks,Logs') { throw "Flow stockpiled asc (tie by name): $(Get-FlowOrder 'Stockpiled' $false)" }
    $checks++

    # Collapse state (own +/- groups when TImprove 4 UI is absent).
    $collapse = [Activator]::CreateInstance($mod.GetType('TimberbornSettlementStats.CollapseBook', $true))
    if ($collapse.IsCollapsed('a') -or -not $collapse.Toggle('a') -or $collapse.Toggle('a')) { throw 'CollapseBook toggle.' }
    $collapse.SetAll([string[]]@('a', 'b', 'c'), $true)
    if ($collapse.Count -ne 3 -or -not $collapse.IsCollapsed('b')) { throw 'CollapseBook collapse all.' }
    $collapse.SetAll([string[]]@('a', 'b'), $false)
    if ($collapse.IsCollapsed('a') -or -not $collapse.IsCollapsed('c')) { throw 'CollapseBook expand all must touch only the given keys.' }
    # Sorting keys are not group identities (every Power network has an empty one).
    # Reattaching the same group keeps its state; another group must never share that state.
    $identity = $collapse.GetType().GetMethod('KeyFor')
    if ($null -eq $identity) { throw 'Regression: collapse keys must identify group objects, not sorting keys.' }
    $networkA = [object]::new(); $networkB = [object]::new()
    $keyA = $identity.Invoke($collapse, @($networkA)); $keyB = $identity.Invoke($collapse, @($networkB))
    if ($keyA -eq $keyB -or $keyA -ne $identity.Invoke($collapse, @($networkA))) { throw 'Collapse identity must be distinct and stable.' }
    $collapse.SetAll([string[]]@($keyA, $keyB), $true)
    $null = $collapse.Toggle($keyB)
    if (-not $collapse.IsCollapsed($keyA) -or $collapse.IsCollapsed($keyB)) { throw 'Expanding one network changed another network.' }
    $checks++
    # Whose +/- buttons: ours without TImprove whatever the choice; with it, only for "Settlement Stats".
    $groupCollapse = $mod.GetType('TimberbornSettlementStats.GroupCollapse', $true)
    $modeType = $mod.GetType('TimberbornSettlementStats.CollapseMode', $true)
    $choose = $groupCollapse.GetMethod('Choose')
    foreach ($case in @(@($false, 'Auto', $true), @($false, 'TImprove', $true), @($true, 'Auto', $false), @($true, 'TImprove', $false), @($true, 'SettlementStats', $true))) {
        if ($choose.Invoke($null, @($case[0], [Enum]::Parse($modeType, $case[1]))) -ne $case[2]) { throw "Collapse choice $($case[0]) $($case[1])." }
    }
    if ($mod.GetReferencedAssemblies() | Where-Object Name -like 'ModSettings*') { throw 'The main assembly must not reference Mod Settings (optional).' }
    $checks++

    # Building filter and sort.
    $stateType = $mod.GetType('TimberbornSettlementStats.BuildingFilterState', $true)
    $factsType = $mod.GetType('TimberbornSettlementStats.BuildingFacts', $true)
    $tri = $mod.GetType('TimberbornSettlementStats.TriState', $true)
    $sortKey = $mod.GetType('TimberbornSettlementStats.BuildingSortKey', $true)
    function New-Facts($name, $district, $statuses, $issues, $paused, $wp, $workers, $desired, $max, $distance = -1, $productivity = -1) {
        $f = [Activator]::CreateInstance($factsType)
        if ($distance -ge 0) { $f.HasDistance = $true; $f.Distance = [single]$distance }
        if ($productivity -ge 0) { $f.HasProductivity = $true; $f.Productivity = [single]$productivity }
        $f.Name = $name; $f.District = $district; $f.Statuses = $statuses; $f.IssueCount = $issues; $f.Paused = $paused
        $f.HasWorkplace = $wp; $f.Workers = $workers; $f.DesiredWorkers = $desired; $f.MaxWorkers = $max
        return $f
    }
    $list = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($factsType))
    $list.Add((New-Facts 'Lumber Mill' 'North' "No input`n" 1 $false $true 1 2 2 12.5 0.4))
    $list.Add((New-Facts 'Farmhouse' 'South' '' 0 $true $true 0 3 3 3))
    $list.Add((New-Facts 'Warehouse' $null '' 0 $false $false 0 0 0))
    $list.Add((New-Facts 'Bakery' 'South' '' 0 $false $true 2 2 2 40 0.9))
    $state = [Activator]::CreateInstance($stateType)
    function Get-Names { @($state.Order($list) | ForEach-Object { $list[$_].Name }) -join ',' }
    function Get-Accepted { @(0..3 | Where-Object { $state.Accepts($list[$_]) } | ForEach-Object { $list[$_].Name }) -join ',' }
    if ((Get-Names) -ne 'Lumber Mill,Farmhouse,Warehouse,Bakery') { throw 'Default sort must keep game order.' }
    $state.Sort = [Enum]::Parse($sortKey, 'Workers')
    if ((Get-Names) -ne 'Farmhouse,Lumber Mill,Bakery,Warehouse') { throw "Workers ascending: $(Get-Names)" }
    $state.Descending = $true
    if ((Get-Names) -ne 'Bakery,Lumber Mill,Farmhouse,Warehouse') { throw "Workers descending (non-workplace last): $(Get-Names)" }
    $state.Sort = [Enum]::Parse($sortKey, 'FreeSlots')
    if ((Get-Names) -ne 'Farmhouse,Lumber Mill,Bakery,Warehouse') { throw "Free slots descending: $(Get-Names)" }
    # Distance to district center; buildings without a district go last in both directions.
    $state.Sort = [Enum]::Parse($sortKey, 'Distance'); $state.Descending = $false
    if ((Get-Names) -ne 'Farmhouse,Lumber Mill,Bakery,Warehouse') { throw "Distance ascending: $(Get-Names)" }
    $state.Descending = $true
    if ((Get-Names) -ne 'Bakery,Lumber Mill,Farmhouse,Warehouse') { throw "Distance descending (no district last): $(Get-Names)" }
    # Road distances as the game shows them (a building at 77 must come before one at 80).
    $roads = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($factsType))
    $roads.Add((New-Facts 'Bakery' 'South' '' 0 $false $true 0 0 0 80)); $roads.Add((New-Facts 'Bakery' 'South' '' 0 $false $true 0 0 0 77)); $roads.Add((New-Facts 'Bakery' 'South' '' 0 $false $true 0 0 0 79))
    $state.Descending = $false
    if ((@($state.Order($roads) | ForEach-Object { $roads[$_].Distance }) -join ',') -ne '77,79,80') { throw 'Road distance ascending.' }
    $state.Descending = $true
    if ((@($state.Order($roads) | ForEach-Object { $roads[$_].Distance }) -join ',') -ne '80,79,77') { throw 'Road distance descending.' }
    # Productivity; buildings without a counter go last in both directions.
    $state.Sort = [Enum]::Parse($sortKey, 'Productivity'); $state.Descending = $false
    if ((Get-Names) -ne 'Lumber Mill,Bakery,Farmhouse,Warehouse') { throw "Productivity ascending: $(Get-Names)" }
    $state.Descending = $true
    if ((Get-Names) -ne 'Bakery,Lumber Mill,Farmhouse,Warehouse') { throw "Productivity descending: $(Get-Names)" }
    $next = $stateType.GetMethod('Next', [Type[]]@($sortKey))
    if ($next.Invoke($null, @([Enum]::Parse($sortKey, 'Productivity'))).ToString() -ne 'Default') { throw 'Sort cycle must wrap after Productivity.' }
    $state.Sort = [Enum]::Parse($sortKey, 'Name'); $state.Descending = $false
    if ((Get-Names) -ne 'Bakery,Farmhouse,Lumber Mill,Warehouse') { throw "Name: $(Get-Names)" }
    $state.Paused = [Enum]::Parse($tri, 'Yes')
    if ((Get-Accepted) -ne 'Farmhouse') { throw "Paused only: $(Get-Accepted)" }
    $state.Paused = [Enum]::Parse($tri, 'No'); $state.Issues = [Enum]::Parse($tri, 'Yes')
    if ((Get-Accepted) -ne 'Lumber Mill') { throw "Issues: $(Get-Accepted)" }
    $state.Issues = [Enum]::Parse($tri, 'Any'); $state.Understaffed = [Enum]::Parse($tri, 'Yes')
    if ((Get-Accepted) -ne 'Lumber Mill') { throw "Understaffed, not paused: $(Get-Accepted)" }
    $state.Understaffed = [Enum]::Parse($tri, 'Any'); $state.Paused = [Enum]::Parse($tri, 'Any'); $state.Text = 'no input'
    if ((Get-Accepted) -ne 'Lumber Mill') { throw "Status text: $(Get-Accepted)" }
    $state.Text = 'south'
    if ((Get-Accepted) -ne 'Farmhouse,Bakery') { throw "District text: $(Get-Accepted)" }
    $checks++

    # The Population character list is not the Population statistics graphs.
    $characterFacts = $mod.GetType('TimberbornSettlementStats.CharacterFacts', $true)
    $characterState = $mod.GetType('TimberbornSettlementStats.CharacterFilterState', $true)
    $characterSort = $mod.GetType('TimberbornSettlementStats.CharacterSortKey', $true)
    $employment = $mod.GetType('TimberbornSettlementStats.CharacterEmploymentFilter', $true)
    function New-CharacterFacts($name, $age, $hasWorker, $employed, $issues, $statuses) {
        $f = [Activator]::CreateInstance($characterFacts)
        $f.Name = $name; $f.HasAge = $age -ge 0; $f.Age = [Math]::Max(0, $age)
        $f.HasWorker = $hasWorker; $f.Employed = $employed; $f.IssueCount = $issues; $f.Statuses = $statuses
        return $f
    }
    $characters = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($characterFacts))
    $characters.Add((New-CharacterFacts 'Bea' 20 $true $true 0 ''))
    $characters.Add((New-CharacterFacts 'Abe' 3 $false $false 1 'Hungry'))
    $characters.Add((New-CharacterFacts 'Bolt' -1 $true $false 0 ''))
    $characters.Add((New-CharacterFacts 'Cora' 50 $true $false 0 ''))
    $cs = [Activator]::CreateInstance($characterState)
    function Character-Names { @($cs.Order($characters) | ForEach-Object { $characters[$_].Name }) -join ',' }
    function Accepted-Characters { @(0..3 | Where-Object { $cs.Accepts($characters[$_]) } | ForEach-Object { $characters[$_].Name }) -join ',' }
    if ((Character-Names) -ne 'Bea,Abe,Bolt,Cora') { throw 'Characters: default order changed.' }
    $cs.Text = ' hungry '
    if ((Accepted-Characters) -ne 'Abe') { throw 'Characters: name/status search failed.' }
    $cs.ResetFilters(); $cs.Employment = [Enum]::Parse($employment, 'Unemployed')
    if ((Accepted-Characters) -ne 'Bolt,Cora') { throw 'Characters: children must not be classified as unemployed workers.' }
    $cs.Employment = [Enum]::Parse($employment, 'Employed')
    if ((Accepted-Characters) -ne 'Bea') { throw 'Characters: employment filter failed.' }
    $cs.Employment = [Enum]::Parse($employment, 'NonWorker')
    if ((Accepted-Characters) -ne 'Abe') { throw 'Characters: non-worker filter failed.' }
    $cs.ResetFilters(); $cs.Issues = [Enum]::Parse($tri, 'Yes')
    if ((Accepted-Characters) -ne 'Abe') { throw 'Characters: issue filter failed.' }
    $cs.ResetFilters(); $cs.Sort = [Enum]::Parse($characterSort, 'Age')
    if ((Character-Names) -ne 'Abe,Bea,Cora,Bolt') { throw 'Characters: age ascending failed.' }
    $cs.Descending = $true
    if ((Character-Names) -ne 'Cora,Bea,Abe,Bolt') { throw 'Characters: unknown age must stay last descending.' }
    $cs.Sort = [Enum]::Parse($characterSort, 'Name'); $cs.Descending = $false
    if ((Character-Names) -ne 'Abe,Bea,Bolt,Cora') { throw 'Characters: name order failed.' }
    foreach ($name in [Enum]::GetNames($characterSort)) { if ("SettlementStats.CharacterSort$name" -notin $locIds) { throw "Missing character sort: $name" } }
    foreach ($name in [Enum]::GetNames($employment)) { if ("SettlementStats.Employment$name" -notin $locIds) { throw "Missing employment filter: $name" } }
    $checks++

    # Dynamic localization keys built from enum names.
    foreach ($name in [Enum]::GetNames($tri)) { if ("SettlementStats.$name" -notin $locIds) { throw "Missing localization key: SettlementStats.$name" } }
    foreach ($name in [Enum]::GetNames($sortKey)) { if ("SettlementStats.Sort$name" -notin $locIds) { throw "Missing localization key: SettlementStats.Sort$name" } }
    $checks++
    # One Mod Settings switch per statistic, each with a name and tooltip.
    $feature = $mod.GetType('TimberbornSettlementStats.Feature', $true)
    foreach ($name in [Enum]::GetNames($feature)) {
        foreach ($id in "SettlementStats.Feature$name", "SettlementStats.Feature${name}Tooltip") { if ($id -notin $locIds) { throw "Missing localization key: $id" } }
    }
    $features = $mod.GetType('TimberbornSettlementStats.Features', $true)
    $power = [Enum]::Parse($feature, 'Power')
    $features.GetMethod('SetWanted').Invoke($null, @($power, $false))
    if (-not $features.GetMethod('On').Invoke($null, @($power))) { throw 'Features: a switch must not change the running session before Snapshot.' }
    $null = $features.GetMethod('Snapshot').Invoke($null, $null)
    if ($features.GetMethod('On').Invoke($null, @($power))) { throw 'Features: Snapshot must apply the wanted switches.' }
    $features.GetMethod('SetWanted').Invoke($null, @($power, $true)); $null = $features.GetMethod('Snapshot').Invoke($null, $null)
    $checks++
    # Power stats (merged from the Power Stats mod): tab wiring and the pure power math.
    $tab = $mod.GetType('TimberbornSettlementStats.PowerStatsTab', $true)
    if ($tab.BaseType.FullName -ne 'Timberborn.BatchControl.BatchControlTab') { throw 'Power stats tab must derive from BatchControlTab.' }
    $order = $mod.GetType('TimberbornSettlementStats.PowerStatsModuleProvider', $true).GetField('TabOrder', $flags).GetRawConstantValue()
    $flowOrder = $mod.GetType('TimberbornSettlementStats.GoodFlowModuleProvider', $true).GetField('TabOrder', $flags).GetRawConstantValue()
    if ($order -ne $powerBinding.Order -or $order -in @(0..8 + 90, 91, 94, $flowOrder)) { throw "Power tab order $order clashes with a stock, Good flow or Automation Organizer tab, or differs from the key binding." }
    $checks++

    $calc = $mod.GetType('TimberbornSettlementStats.PowerStatsCalculator', $true)
    $netType = $mod.GetType('TimberbornSettlementStats.NetworkSample', $true)
    $bType = $mod.GetType('TimberbornSettlementStats.BuildingSample', $true)
    function Call($name, [object[]]$arguments) { $calc.GetMethod($name).Invoke($null, $arguments) }

    # Battery time: hph / hp = hours (BatteryService charges and drains surplus * FixedDeltaTimeInHours per tick).
    if ((Call 'HoursUntilEmpty' @(100, 150, 500)) -ne 10) { throw 'HoursUntilEmpty: 500 hph at -50 hp must be 10 h.' }
    if ($null -ne (Call 'HoursUntilEmpty' @(150, 100, 500)) -or $null -ne (Call 'HoursUntilEmpty' @(100, 150, 0))) { throw 'HoursUntilEmpty: no drain or no charge must be null.' }
    if ((Call 'HoursUntilFull' @(200, 100, 300, 1000)) -ne 7 -or $null -ne (Call 'HoursUntilFull' @(200, 100, 1000, 1000))) { throw 'HoursUntilFull wrong.' }
    $checks++
    $fmt = @{ '0.4' = '<1 h'; '5.9' = '5 h'; '24' = '1 d'; '30' = '1 d 6 h'; '167' = '6 d 23 h'; '168' = '1 wk'; '400' = '2 wk 2 d'; '-1' = '?' }
    foreach ($k in $fmt.Keys) {
        $got = Call 'FormatDuration' @([single]$k, [single]24)
        if ($got -ne $fmt[$k]) { throw "FormatDuration($k) = $got, expected $($fmt[$k])." }
    }
    if ((Call 'FormatDuration' @([single]30, [single]20)) -ne '1 d 10 h') { throw 'FormatDuration must use the game day length.' }
    $checks++

    # Two networks: #1 drains its batteries, #2 has surplus and fills them.
    $nets = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($netType))
    foreach ($n in @(@(1, 100, 150, 500, 1000), @(2, 300, 120, 100, 4600))) {
        $s = [Activator]::CreateInstance($netType); $s.Id = $n[0]; $s.Supply = $n[1]; $s.Demand = $n[2]; $s.Charge = $n[3]; $s.Capacity = $n[4]; $nets.Add($s)
    }
    $blds = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($bType))
    function Add-B($net, $name, $group, $gen, $con, $bat, $in, $out, $charge) {
        $b = [Activator]::CreateInstance($bType); $b.Network = $net; $b.Building = $name; $b.Group = $group
        $b.IsGenerator = $gen; $b.IsConsumer = $con; $b.IsBattery = $bat; $b.Input = $in; $b.Output = $out; $b.Charge = $charge; $blds.Add($b)
    }
    Add-B 1 'Water Wheel' 'Power' $true $false $false 0 50 0
    Add-B 1 'Water Wheel' 'Power' $true $false $false 0 50 0
    Add-B 1 'Grill' 'Food' $false $true $false 100 0 0
    Add-B 1 'Lumber Mill' 'Wood' $false $true $false 50 0 0
    Add-B 1 'Gravity Battery' 'Power' $false $false $true 0 0 500
    Add-B 2 'Large Windmill' 'Power' $true $false $false 0 300 0
    Add-B 2 'Grill' 'Food' $false $true $false 120 0 0
    Add-B 2 'Grill' 'Food' $false $true $false 0 0 0
    Add-B 2 'Lumber Mill' '' $false $true $false 0 0 0
    Add-B 2 'Gravity Battery' 'Power' $false $false $true 0 0 100
    $all = Call 'Build' @($nets, $blds, $null)
    if ($all.Total.Supply -ne 400 -or $all.Total.Demand -ne 270 -or $all.Total.Charge -ne 600 -or $all.Total.Capacity -ne 5600 -or $all.Total.Batteries -ne 2) { throw 'Build: wrong totals.' }
    if ($all.FirstEmptyHours -ne 10 -or $all.FirstEmptyNetwork -ne 1) { throw 'Build: a draining network must not be hidden by another network''s surplus.' }
    if ($all.Networks[0].Label -ne '#1 Water Wheel' -or $all.Networks[1].Label -ne '#2 Large Windmill') { throw "Build: network labels $($all.Networks[0].Label), $($all.Networks[1].Label)." }
    $grill = $all.DemandByBuilding[0]
    if ($grill.Name -ne 'Grill' -or $grill.Buildings -ne 3 -or $grill.Active -ne 2 -or $grill.Power -ne 220) { throw 'Build: demand by building wrong.' }
    $groups = (@($all.DemandByGroup | ForEach-Object { "$($_.Name)=$($_.Power)" }) -join ',')
    if ($groups -ne 'Food=220,Wood=50,Other=0') { throw "Build: demand by type: $groups" }
    if ((@($all.SupplyByBuilding | ForEach-Object { "$($_.Name)=$($_.Power)x$($_.Buildings)" }) -join ',') -ne 'Large Windmill=300x1,Water Wheel=100x2') { throw 'Build: production by building wrong.' }
    if ($all.StorageByBuilding[0].Power -ne 600) { throw 'Build: stored by building wrong.' }
    # Science keeps only science producers; the rest of the Science toolbar group is bot manufacturing.
    if ((Call 'TypeFor' @('Science', 'Science', $true)) -ne 'Science' -or (Call 'TypeFor' @('Science', 'Science', $false)) -ne 'Bot Manufacturing' -or
        (Call 'TypeFor' @('Wood', 'Wood', $false)) -ne 'Wood' -or $null -ne (Call 'TypeFor' @($null, $null, $false))) { throw 'TypeFor wrong.' }
    $checks++
    # PS-002: each line lists its buildings (largest first) so the grouping can be checked in game.
    $food = $all.DemandByGroup[0]
    if ($food.Members.Count -ne 3 -or $food.Members[0].Input -ne 120 -or $food.Members[2].Input -ne 0) { throw 'Build: type members missing or unordered.' }
    if ((@($all.DemandByGroup | ForEach-Object { $_.Members.Count }) | Measure-Object -Sum).Sum -ne 5) { throw 'Build: every consumer must be in exactly one type.' }
    $checks++
    $one = Call 'Build' @($nets, $blds, [Nullable[int]]2)
    if ($one.Total.Supply -ne 300 -or $one.Total.Label -ne '#2 Large Windmill' -or $one.DemandByBuilding.Count -ne 2 -or $one.Networks.Count -ne 2) { throw 'Build: one-network scope wrong.' }
    if ((Call 'Status' @($one.Total, [single]24)) -ne 'batteries full in 1 d 1 h') { throw "Status (filling): $(Call 'Status' @($one.Total, [single]24))" }
    if ((Call 'Status' @($all.Networks[0], [single]24)) -ne 'batteries empty in 10 h') { throw 'Status (draining).' }
    $empty = [Activator]::CreateInstance($netType); $empty.Id = 3; $empty.Supply = 50; $empty.Demand = 200
    $lone = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($netType)); $lone.Add($empty)
    $under = Call 'Build' @($lone, [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($bType)), $null)
    if ((Call 'Status' @($under.Total, [single]24)) -ne 'underpowered: 25% of demand met' -or $under.Networks[0].Label -ne '#3') { throw 'Status (underpowered, no batteries).' }
    if ((Call 'Signature' @($all, [single]24)) -eq (Call 'Signature' @($one, [single]24))) { throw 'Signature must change with the scope.' }
    $threw = $false
    try { $null = Call 'Build' @($null, $blds, $null) } catch { $threw = $true }
    if (-not $threw) { throw 'Build accepted null networks.' }
    $checks++
    # Automations (merged from Automation Organizer 0.1.10.0): wiring, cycle guards, model fixtures.
    $aoName = 'TimberbornAutomationOrganizer'
    $modAssemblyName = $mod.GetName().Name
    $flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static,DeclaredOnly'
    foreach ($type in $mod.GetTypes() | Where-Object Namespace -eq $aoName) {
        $null = $type.GetFields($flags); $null = $type.GetMethods($flags); $null = $type.GetConstructors($flags)
    }
    $tab = $mod.GetType("$aoName.AutomationOrganizerTab", $true)
    if ($tab.BaseType.FullName -ne 'Timberborn.BatchControl.BatchControlTab') { throw 'Tab must derive from BatchControlTab.' }
    $order = $mod.GetType("$aoName.AutomationOrganizerModuleProvider", $true).GetField('TabOrder', $flags).GetRawConstantValue()
    # 0-8, 90, 91 stock; 92 Good flow; 93 Power stats; 20 Automation Tools.
    if ($order -ne $aoBinding.Order -or $order -in @(0..8 + 20, 90, 91, $flowOrder, 93)) { throw "Automations tab order $order clashes with another tab, or differs from the key binding." }
    # The game calls the mod's write paths only through these members: fail if the game build renamed them.
    $gameTypes = @{
        'Timberborn.Automation.Automatable' = @('SetInput', 'get_Input')
        'Timberborn.Automation.AutomatorConnection' = @('Connect', 'get_Transmitter', 'get_Receiver')
        'Timberborn.Automation.Automator' = @('get_OutputConnections', 'get_InputConnections', 'get_AutomatorName')
        'Timberborn.ToolSystem.IToolFinder' = @('TryFindTool')
        'Timberborn.SelectionSystem.EntitySelectionService' = @('SelectAndFocusOn')
    }
    foreach ($t in $gameTypes.Keys) {
        $asm = $context.LoadFromAssemblyPath((Join-Path $managed ((($t -split '\.')[0..1] -join '.') + '.dll')))
        $gt = $asm.GetType($t, $true)
        foreach ($m in $gameTypes[$t]) { if (-not $gt.GetMethod($m)) { throw "Game member missing: $t.$m" } }
    }
    $checks++

    # AO-001 0.1.1.0 crashed the game on load: "Cyclic dependency: IBatchControlBox =>
    # BatchControlBoxTabController => IEnumerable<BatchControlModule> => AutomationOrganizerTab =>
    # IBatchControlBox". Walk the constructor dependencies of the tab module (mod and game classes,
    # the way Bindito builds them) and fail if any path reaches the batch control box.
    $cycle = Find-BoxDependency $mod.GetType("$aoName.AutomationOrganizerModuleProvider", $true)
    if ($cycle) { throw "Constructor dependency cycle risk: $cycle" }
    $checks++

    # Building panel parts: the game's EntityPanel takes every EntityPanelModule, so nothing we
    # inject there may lead back to the panel (or to the batch window).
    $panelForbidden = @('Timberborn.EntityPanelSystem.EntityPanel', 'Timberborn.EntityPanelSystem.IEntityPanel',
        'Timberborn.BatchControl.IBatchControlBox', 'Timberborn.BatchControl.BatchControlBox', 'Timberborn.BatchControl.BatchControlBoxTabController')
    $cycle = Find-BoxDependency $mod.GetType("$aoName.AutomationPanelModuleProvider", $true) $panelForbidden
    if ($cycle) { throw "Constructor dependency cycle risk (building panel): $cycle" }
    $checks++

    $model =$mod.GetType("$aoName.AutomationModel", $true)
    $sType = $mod.GetType("$aoName.AutomationSample", $true)
    $lType = $mod.GetType("$aoName.LinkSample", $true)
    function Call($method, [object[]]$arguments) { $model.GetMethod($method).Invoke($null, $arguments) }

    # Categories by transmitter kind.
    $kinds = @{ 'ResourceCounter|Food' = 'Food'; 'ResourceCounter|' = 'Resources'; 'DepthSensor|' = 'Water'; 'FlowSensor|' = 'Water'
        'ContaminationSensor|' = 'Badwater'; 'PowerMeter|' = 'Power'; 'Lever|' = 'Levers'; 'Unknown|' = 'Other' }
    foreach ($k in $kinds.Keys) {
        $kind, $group = $k -split '\|'
        $got = Call 'CategoryForKind' @($kind, $group)
        if ($got -ne $kinds[$k]) { throw "CategoryForKind($k) = $got, expected $($kinds[$k])." }
    }
    if ($null -ne (Call 'CategoryForKind' @('Relay', $null))) { throw 'Relays take their category from inputs.' }
    $checks++

    # Health order is lost input, error, unused; an unfinished automation is skipped.
    $hType = $mod.GetType("$aoName.HealthInput", $true)
    $hList = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($hType))
    function New-H($id, $hname, $finished, $isError, $isLoop, $usages, $lostFrom, $flips = 0) {
        $h = [Activator]::CreateInstance($hType); $h.Id = $id; $h.Name = $hname; $h.Finished = $finished
        $h.IsError = $isError; $h.IsLoop = $isLoop; $h.Usages = $usages; $h.Flips = $flips
        if ($null -ne $lostFrom) { $h.LostFrom = $lostFrom } # PowerShell would store "" for $null
        $hList.Add($h)
    }
    New-H 1 'Error one' $true $true $false 1 $null
    New-H 2 'Lost one' $true $false $false 1 'Depth sensor'
    New-H 3 'Unfinished loop' $false $false $true 1 $null
    New-H 4 'Unused one' $true $false $false 0 $null
    New-H 5 'Noisy one' $true $false $false 1 $null 9
    # Find takes the noisy threshold explicitly (reflection does not apply the default).
    $found = $mod.GetType("$aoName.AutomationHealthModel", $true).GetMethod('Find').Invoke($null, @($hList, 6))
    $got = @($found | ForEach-Object { "$($_.Kind):$($_.Name)" })
    if (($got -join ' | ') -ne 'Lost:Lost one | Error:Error one | Noisy:Noisy one | Unused:Unused one') { throw "Health order wrong: $($got -join ' | ')." }
    $checks++

    # Noisy means more than the threshold: 6 changes in the last hour is not noisy, 7 is.
    $hList.Clear()
    New-H 6 'Six' $true $false $false 1 $null 6
    New-H 7 'Seven' $true $false $false 1 $null 7
    $edge = @($mod.GetType("$aoName.AutomationHealthModel", $true).GetMethod('Find').Invoke($null, @($hList, 6)) | ForEach-Object Name)
    if (($edge -join ',') -ne 'Seven') { throw "Noisy threshold wrong: $($edge -join ',')." }
    $checks++

    # The signal history hooks Automator.SetStateInternal(AutomatorState) by name, by hand.
    $automatorAsm = $context.LoadFromAssemblyPath((Join-Path $managed 'Timberborn.Automation.dll'))
    $automatorType = $automatorAsm.GetType('Timberborn.Automation.Automator', $true)
    $setState = @($automatorType.GetMethods([Reflection.BindingFlags]'Public,NonPublic,Instance') | Where-Object Name -eq 'SetStateInternal')
    if ($setState.Count -ne 1 -or $setState[0].IsPublic) { throw 'Automator.SetStateInternal: expected one non-public instance method.' }
    $setParams = @($setState[0].GetParameters())
    if ($setParams.Count -ne 1 -or $setParams[0].ParameterType.FullName -ne 'Timberborn.Automation.AutomatorState') { throw 'Automator.SetStateInternal: expected one AutomatorState parameter.' }
    $checks++

    # Fixture: counters for Food / Materials / Water, a depth sensor, a relay fed by Food only,
    # a relay mixing Food+Materials, a relay with no input, and a relay loop fed by Water.
    $samples = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($sType))
    $keys = @{}
    function New-S($id, $sname, $type, $cat) {
        $s = [Activator]::CreateInstance($sType); $s.Id = $id; $s.Name = $sname; $s.Type = $type; $s.BaseCategory = $cat; $samples.Add($s); $s
    }
    function Add-L($s, $building, $district, $receiver) {
        $l = [Activator]::CreateInstance($lType); $l.Building = $building; $l.District = $district
        if ($null -ne $receiver) { $lType.GetProperty('ReceiverAutomation').SetValue($l, [int]$receiver) }
        $l.Key = "$($s.Id):${building}:$($s.Links.Count)"; $keys[$l.Key] = $l; $s.Links.Add($l); $l
    }
    $berries = New-S 1 'Berries low' 'Resource Counter' 'Food'
    $logs = New-S 2 'Logs low' 'Resource Counter' 'Materials'
    $water = New-S 3 'Water tank' 'Resource Counter' 'Water'
    $depth = New-S 4 'River depth' 'Depth Sensor' 'Water'
    $foodRelay = New-S 5 'Food AND' 'Relay' $null
    $mixRelay = New-S 6 'Mixed OR' 'Relay' $null
    $lone = New-S 7 'Spare relay' 'Relay' $null
    $loopA = New-S 8 'Loop A' 'Relay' $null
    $loopB = New-S 9 'Loop B' 'Relay' $null
    $foodRelay.Inputs.Add(1); $mixRelay.Inputs.Add(1); $mixRelay.Inputs.Add(2)
    $loopA.Inputs.Add(9); $loopA.Inputs.Add(3); $loopB.Inputs.Add(8)
    $null = Add-L $berries 'Gatherer Flag' 'East' $null
    $null = Add-L $berries 'Gatherer Flag' 'West' $null
    $null = Add-L $berries 'Grill' 'East' $null
    $null = Add-L $berries 'Food AND' $null 5
    $null = Add-L $berries 'Mixed OR' $null 6
    $null = Add-L $logs 'Lumberjack Flag' 'East' $null
    $null = Add-L $logs 'Mixed OR' $null 6
    $null = Add-L $water 'Water Pump' 'East' $null
    $null = Add-L $water 'Loop A' $null 8
    $null = Add-L $foodRelay 'Grill' 'West' $null
    $null = Add-L $loopA 'Loop B' $null 9
    $null = Add-L $loopB 'Loop A' $null 8
    $sortType = $mod.GetType("$aoName.AutomationSort", $true)
    function Sort-By($n) { [Enum]::Parse($sortType, $n) }
    $groups = $model.GetMethod('Build').Invoke($null, @($samples, (Sort-By 'Name'), $false))  # direct: a function would unroll the List
    $names = @($groups | ForEach-Object { "$($_.Name)=$((@($_.Automations | ForEach-Object { $_.Sample.Id })) -join '+')" }) -join ','
    if ($names -ne 'Food=1+5,Materials=2,Water=8+9+4+3,Logic=7,Logic (mixed inputs)=6') { throw "Build: groups $names" }
    $berryLine = $groups[0].Automations[0]
    if ((Call 'Uses' @($berryLine, 4)) -ne 'Gatherer Flag ×2, Food AND ×1, Grill ×1, Mixed OR ×1') { throw "Uses: $(Call 'Uses' @($berryLine, 4))" }
    if ((Call 'Uses' @($berryLine, 2)) -ne 'Gatherer Flag ×2, Food AND ×1, +2 more types') { throw 'Uses must cut long lists.' }
    if ($berryLine.Links[0].Building -ne 'Gatherer Flag' -or $berryLine.Links[3].ReceiverAutomation -ne 5) { throw 'Links: buildings first, then automations.' }
    if ((Call 'Uses' @($groups[3].Automations[0], 4)) -ne 'not used') { throw 'Unused automation must say so.' }
    if ($groups[0].Buildings -ne 6) { throw "Food group connection count $($groups[0].Buildings)" }
    $checks++

    # Move planning.
    $picked = [Collections.Generic.HashSet[object]]::new()
    foreach ($k in $keys.Keys) { if ($k -like '1:Gatherer*' -or $k -like '1:Food AND*' -or $k -like '2:*') { $null = $picked.Add($k) } }
    $plan = Call 'PlanMove' @($samples, $picked, 2)
    if ($plan.Steps.Count -ne 3 -or $plan.AlreadyThere -ne 2 -or $plan.WouldLoop -ne 0) { throw "PlanMove to Logs: $($plan.Steps.Count)/$($plan.AlreadyThere)/$($plan.WouldLoop)" }
    $text = Call 'Describe' @($plan)
    if ($text -notlike 'Move 3 connections to "Logs low"?*from "Berries low": Food AND, Gatherer Flag ×2*Skipped 2 already using it.*not saved*') { throw "Describe: $text" }
    $toRelay = [Collections.Generic.HashSet[object]]::new(); $null = $toRelay.Add('1:Food AND:3')
    $plan = Call 'PlanMove' @($samples, $toRelay, 5)
    if ($plan.Steps.Count -ne 0 -or $plan.WouldLoop -ne 1) { throw 'Moving a relay input onto the relay itself must be refused.' }
    $intoLoop = [Collections.Generic.HashSet[object]]::new(); $null = $intoLoop.Add('3:Loop A:1')
    $plan = Call 'PlanMove' @($samples, $intoLoop, 9)
    if ($plan.Steps.Count -ne 0 -or $plan.WouldLoop -ne 1) { throw 'A move that feeds an automation back into itself must be refused.' }
    $plan = Call 'PlanMove' @($samples, $intoLoop, 1)
    if ($plan.Steps.Count -ne 1 -or $plan.Steps[0].From.Id -ne 3) { throw 'Plain relay input move must be planned.' }
    $threw = $false
    try { $null = Call 'PlanMove' @($samples, $picked, 99) } catch { $threw = $true }
    if (-not $threw) { throw 'PlanMove accepted an unknown destination.' }
    $empty = Call 'Build' @([Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($sType)), (Sort-By 'Name'), $false)
    if (@($empty).Count -ne 0) { throw 'Empty input must give no groups.' }
    $checks++

    # Sort by: within each category, unused first or most used first; name breaks ties.
    function Order($mode, $desc) { $g = $model.GetMethod('Build').Invoke($null, @($samples, (Sort-By $mode), $desc)); @($g | ForEach-Object { "$($_.Name)=$((@($_.Automations | ForEach-Object { $_.Sample.Id })) -join '+')" }) -join ',' }
    # Water links: Loop A 1, Loop B 1, River depth 0, Water tank 2. Food: Berries 5, Food AND 1.
    if ((Order 'Usage' $false) -ne 'Food=5+1,Materials=2,Water=4+8+9+3,Logic=7,Logic (mixed inputs)=6') { throw "Usage asc: $(Order 'Usage' $false)" }
    if ((Order 'Usage' $true) -ne 'Food=1+5,Materials=2,Water=3+8+9+4,Logic=7,Logic (mixed inputs)=6') { throw "Usage desc: $(Order 'Usage' $true)" }
    # Name descending reverses each group, groups keep their order.
    $reversed = (Order 'Name' $false).Split(',') | ForEach-Object { $n, $ids = $_.Split('='); "$n=$(($ids.Split('+'))[-1..-($ids.Split('+').Count)] -join '+')" }
    if ((Order 'Name' $true) -ne ($reversed -join ',')) { throw "Name desc: $(Order 'Name' $true)" }
    $checks++

    # Panel tags: a sensor tags its own category; mixed logic tags each input category.
    $byIdLines = @{}; foreach ($g in $groups) { foreach ($l in $g.Automations) { $byIdLines[$l.Sample.Id] = $l } }
    if (($byIdLines[1].Tags -join '|') -ne 'Food') { throw "Tags of 1: $($byIdLines[1].Tags -join '|')" }
    if (($byIdLines[6].Tags -join '|') -notmatch '\|') { throw "Mixed logic should have several tags: $($byIdLines[6].Tags -join '|')" }
    if (($byIdLines[7].Tags -join '|') -ne 'Logic') { throw "Unfed logic tag: $($byIdLines[7].Tags -join '|')" }
    $checks++

    # Natural order (in-game 0.1.2.0: "Depth Sensor 10, 100, 101, ..., 11").
    $sorted = @('Depth Sensor 10', 'Depth Sensor 2', 'depth sensor 1', 'Depth Sensor 100', 'Depth Sensor 02b') | Sort-Object { $_ } -Stable
    $list = [Collections.Generic.List[string]]::new([string[]]$sorted); $list.Sort($model.GetField('Natural').GetValue($null))
    if (($list -join '|') -ne 'depth sensor 1|Depth Sensor 2|Depth Sensor 02b|Depth Sensor 10|Depth Sensor 100') { throw "Natural order: $($list -join '|')" }
    $checks++

    # Redraw signature follows picks and expansion.
    $none = [Collections.Generic.HashSet[int]]::new(); $open = [Collections.Generic.HashSet[int]]::new(); $null = $open.Add(1)
    $a = Call 'Signature' @($groups, $none, $picked); $b = Call 'Signature' @($groups, $open, $picked)
    $c = Call 'Signature' @($groups, $open, [Collections.Generic.HashSet[object]]::new())
    if ($a -eq $b -or $b -eq $c) { throw 'Signature must change with expansion and picks.' }
    $checks++
    # One button shape on every tab: no Button is built outside UiParts (GroupCollapse's
    # per-group +/- keeps its own fixed size).
    $stray = Select-String -Path (Join-Path $root 'src/*.cs') -Pattern 'new Button\b' | Where-Object { $_.Path -notmatch 'UiParts\.cs$|GroupCollapse\.cs$' }
    if ($stray) { throw "Button built outside UiParts: $($stray[0].Filename):$($stray[0].LineNumber)" }
    $checks++
    # Knowledge tab (Beaver Library, optional; reflection only, no reference).
    $declared = [Reflection.BindingFlags]'Public,NonPublic,Static,DeclaredOnly'
    $kOrder = $mod.GetType('TimberbornSettlementStats.KnowledgeStatsModuleProvider', $true).GetField('TabOrder', $declared).GetRawConstantValue()
    if ($kOrder -ne $knowledgeBinding.Order -or $kOrder -in @(0..8 + 20, 90, 91, $flowOrder, 93, 94)) { throw "Knowledge tab order $kOrder clashes with another tab, or differs from the key binding." }
    if (!($loc | Where-Object ID -eq $knowledgeBinding.LocKey)) { throw "Missing localization $($knowledgeBinding.LocKey)." }
    if ($mod.GetReferencedAssemblies() | Where-Object Name -eq 'BeaverLibrary') { throw 'Settlement Stats must not reference BeaverLibrary.' }
    $kApi = $mod.GetType('TimberbornSettlementStats.KnowledgeStatsApi', $true)
    $jobLabel = $kApi.GetMethod('JobLabel', $declared)
    if ($jobLabel.Invoke($null, @('BL_Schoolhouse.IronTeeth')) -ne 'BL_Schoolhouse (IronTeeth)' -or $jobLabel.Invoke($null, @('General')) -ne 'General') { throw 'Knowledge job labels are wrong.' }
    $prettyJob = $kApi.GetMethod('PrettyJob', $declared)
    if ($prettyJob.Invoke($null, @('BL_Schoolhouse.IronTeeth')) -ne 'Schoolhouse' -or $prettyJob.Invoke($null, @('HH_HearthKitchen.Folktails')) -ne 'Hearth Kitchen' -or $prettyJob.Invoke($null, @('General')) -ne 'General') { throw 'Knowledge PrettyJob names are wrong.' }
    $checks++
    if ($BeaverLibraryPath -and (Test-Path -LiteralPath $BeaverLibraryPath -PathType Leaf)) {
        if ($kApi.GetMethod('AssemblyLoaded', $declared).Invoke($null, @())) { throw 'BeaverLibrary reported loaded before it was.' }
        $null = $context.LoadFromAssemblyPath((Resolve-Path -LiteralPath $BeaverLibraryPath).Path)
        if (!$kApi.GetMethod('AssemblyLoaded', $declared).Invoke($null, @())) { throw 'Loaded BeaverLibrary not found.' }
        # Every reflected type, property and method of the API v1 must resolve against the real assembly.
        if (!$kApi.GetMethod('Resolve', $declared).Invoke($null, @())) { throw 'Knowledge statistics API v1 does not resolve against BeaverLibrary.dll.' }
        $problem = $null
        $args1 = [object[]]@($problem)
        if ($null -ne $kApi.GetMethod('Current', $declared).Invoke($null, $args1)) { throw 'Knowledge API returned an instance outside a game.' }
        if ($args1[0] -notmatch 'no knowledge data|UiKnowledgeNoData') { throw "Unexpected Knowledge API message: $($args1[0])" }
        # v1.1 (Library 0.8.1+) adds DailyKnowledgeTotals.FreeHoursGained; the tab shows it only when present.
        $hasHours = $null -ne ($context.Assemblies | Where-Object { $_.GetName().Name -eq 'BeaverLibrary' } | ForEach-Object { $_.GetType('BeaverLibrary.Api.DailyKnowledgeTotals').GetProperty('FreeHoursGained') })
        $resolvedHours = $null -ne $kApi.GetField('_freeHours', $declared).GetValue($null)
        if ($hasHours -ne $resolvedHours) { throw "Free hours column: library has it = $hasHours, tab resolved it = $resolvedHours." }
        # v1.2 (Library 0.9.17+): all 1.2 members resolve exactly when the library has GetSchool.
        $has12 = $null -ne ($context.Assemblies | Where-Object { $_.GetName().Name -eq 'BeaverLibrary' } | ForEach-Object { $_.GetType('BeaverLibrary.Api.IKnowledgeStats').GetMethod('GetSchool') })
        $resolved12 = [bool]$kApi.GetField('_has12Members', $declared).GetValue($null)
        if ($has12 -ne $resolved12) { throw "Knowledge API 1.2: library has it = $has12, tab resolved it = $resolved12." }
        Write-Host "Knowledge API 1.2 resolved: $resolved12"
        $checks++
    } else {
        Write-Warning "No Beaver Library DLL given (-BeaverLibraryPath): Knowledge API resolution not checked."
    }
    # no folder path of the build PC in shipped DLLs (PathMap); checks ASCII and UTF-16 forms.
    foreach ($shipped in Get-ChildItem -LiteralPath $package -Recurse -File | Where-Object { $_.Extension -in '.dll', '.bin' }) {
        $bytes = [IO.File]::ReadAllBytes($shipped.FullName)
        $text = [Text.Encoding]::ASCII.GetString($bytes) + [Text.Encoding]::Unicode.GetString($bytes)
        foreach ($form in @($root, $root.Replace('\', '/'))) {
            if ($text.IndexOf($form, [StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "$($shipped.Name) contains the PC path $form." }
        }
    }
    $checks++
} finally {
    $context.Unload()
}

[pscustomobject]@{
    package     = $package
    assembly    = $dll
    sha256      = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    gameVersion = $gameVersion
    harmony     = $harmonyManifest.Version
    checks      = $checks
} | ConvertTo-Json
