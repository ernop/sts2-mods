# Static & reflection verification for The Bellbound mod against sts2.dll
[CmdletBinding()]
param(
    [string]$DllPath,
    [string]$BellboundDll
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

if (-not $DllPath) {
    $DllPath = Join-Path $HOME ".local/share/Steam/steamapps/common/Slay the Spire 2/data_sts2_linuxbsd_x86_64/sts2.dll"
}
$sts2Dir = Split-Path -Parent $DllPath
if (-not $BellboundDll) {
    $BellboundDll = Join-Path $root "bellbound/bin/bellbound.dll"
}

$sts2Asm = [System.Reflection.Assembly]::LoadFrom($DllPath)
$godotAsm = [System.Reflection.Assembly]::LoadFrom((Join-Path $sts2Dir "GodotSharp.dll"))
$harmonyAsm = [System.Reflection.Assembly]::LoadFrom((Join-Path $sts2Dir "0Harmony.dll"))
$bbAsm = [System.Reflection.Assembly]::LoadFrom($BellboundDll)

# Handle dependencies if needed
[AppDomain]::CurrentDomain.add_AssemblyResolve({
    param($s, $a)
    $name = ($a.Name -split ",")[0]
    foreach ($cand in @((Join-Path $sts2Dir "$name.dll"), (Join-Path (Split-Path -Parent $BellboundDll) "$name.dll"))) {
        if (Test-Path $cand) { return [System.Reflection.Assembly]::LoadFrom($cand) }
    }
    return $null
})

$fail = 0

# 1. Verify all HarmonyPatch & HookCatalog targets in bellbound.dll against sts2.dll
$modRuntimeType = $bbAsm.GetType("Bellbound.Runtime.ModRuntime")
$hookCatalogType = $bbAsm.GetType("Bellbound.Runtime.HookCatalog")
$findMissing = $hookCatalogType.GetMethod("FindMissing", [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Public)
$missingHooks = $findMissing.Invoke($null, $null)
if ($missingHooks.Count -gt 0) {
    Write-Host "FAIL  HookCatalog missing members: $($missingHooks -join ', ')"
    $fail = 1
} else {
    Write-Host "PASS  All HookCatalog targets verified in sts2.dll"
}

# Sync check between BellboundPatches [HarmonyPatch] and HookCatalog
$patchesTxt = [IO.File]::ReadAllText((Join-Path $root "bellbound/Runtime/BellboundPatches.cs"))
$rtTxt = [IO.File]::ReadAllText((Join-Path $root "bellbound/Runtime/ModRuntime.cs"))
$catSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($m in [regex]::Matches($rtTxt, '\b(?:Method|Field|PropertyGetter)\(typeof\((?:MegaCrit\.Sts2\.Core\.Combat\.)?([^)]+)\),\s*"([^"]+)"')) {
    [void]$catSet.Add("$($m.Groups[1].Value.Trim())|$($m.Groups[2].Value.Trim())")
}
foreach ($m in [regex]::Matches($patchesTxt, '\[HarmonyPatch\(typeof\(([^)]+)\),\s*"([^"]+)"')) {
    $pair = "$($m.Groups[1].Value.Trim())|$($m.Groups[2].Value.Trim())"
    if (-not $catSet.Contains($pair)) {
        Write-Host "FAIL  HarmonyPatch($pair) missing from HookCatalog"
        $fail = 1
    }
}

# 2. Verify all Model counts, zero name collisions, embedded assets, and localization keys
$sts2Models = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($t in $sts2Asm.GetTypes()) {
    if ($t.Namespace -like "MegaCrit.Sts2.Core.Models.*") {
        [void]$sts2Models.Add($t.Name)
    }
}

$stringHelperType = $sts2Asm.GetType("MegaCrit.Sts2.Core.Helpers.StringHelper")
$slugify = $stringHelperType.GetMethod("Slugify", [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::Public)

$locType = $bbAsm.GetType("Bellbound.Localization.BellboundLocalization")
$tablesField = $locType.GetField("Tables", [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Public)
$tables = $tablesField.GetValue($null)
$resNames = [System.Collections.Generic.HashSet[string]]::new($bbAsm.GetManifestResourceNames(), [StringComparer]::OrdinalIgnoreCase)

$cardBase = $sts2Asm.GetType("MegaCrit.Sts2.Core.Models.CardModel")
$relicBase = $sts2Asm.GetType("MegaCrit.Sts2.Core.Models.RelicModel")
$potionBase = $sts2Asm.GetType("MegaCrit.Sts2.Core.Models.PotionModel")
$powerBase = $sts2Asm.GetType("MegaCrit.Sts2.Core.Models.PowerModel")

$cards = @(); $relics = @(); $potions = @(); $powers = @()
foreach ($t in $bbAsm.GetTypes()) {
    if ($t.IsAbstract -or $t.IsNested -or $t.Name.StartsWith("<")) { continue }
    if ($sts2Models.Contains($t.Name)) {
        Write-Host "FAIL  Name collision with sts2.dll: $($t.Name)"
        $fail = 1
    }
    if ($t.IsSubclassOf($cardBase)) { $cards += $t }
    elseif ($t.IsSubclassOf($relicBase)) { $relics += $t }
    elseif ($t.IsSubclassOf($potionBase)) { $potions += $t }
    elseif ($t.IsSubclassOf($powerBase)) { $powers += $t }
}

Write-Host "Counts: Cards=$($cards.Count) Relics=$($relics.Count) Potions=$($potions.Count) Powers=$($powers.Count)"
if ($cards.Count -ne 92) { Write-Host "FAIL  Expected 92 cards (91 pool + Ballast), got $($cards.Count)"; $fail = 1 }
if ($relics.Count -ne 9) { Write-Host "FAIL  Expected 9 relics (8 pool + AbyssalBell), got $($relics.Count)"; $fail = 1 }
if ($potions.Count -ne 3) { Write-Host "FAIL  Expected 3 potions, got $($potions.Count)"; $fail = 1 }
if ($powers.Count -ne 23) { Write-Host "FAIL  Expected 23 powers, got $($powers.Count)"; $fail = 1 }

# Check embedded PNGs & loc keys for every card, relic, potion, power
foreach ($c in $cards) {
    $slug = $slugify.Invoke($null, @($c.Name))
    $entryLower = $slug.ToLowerInvariant()
    $res = "bellbound.Assets.cards.$entryLower.png"
    if (-not $resNames.Contains($res)) { Write-Host "FAIL  Missing card asset $res"; $fail = 1 }
    if (-not $tables["cards"].ContainsKey("$slug.title") -or -not $tables["cards"].ContainsKey("$slug.description")) {
        Write-Host "FAIL  Missing loc keys for card $slug"
        $fail = 1
    }
}
foreach ($r in $relics) {
    $slug = $slugify.Invoke($null, @($r.Name))
    $entryLower = $slug.ToLowerInvariant()
    foreach ($sfx in @("", "_outline")) {
        $res = "bellbound.Assets.relics.$entryLower$sfx.png"
        if (-not $resNames.Contains($res)) { Write-Host "FAIL  Missing relic asset $res"; $fail = 1 }
    }
    if (-not $tables["relics"].ContainsKey("$slug.title") -or -not $tables["relics"].ContainsKey("$slug.description") -or -not $tables["relics"].ContainsKey("$slug.flavor")) {
        Write-Host "FAIL  Missing loc keys for relic $slug"
        $fail = 1
    }
}
foreach ($p in $potions) {
    $slug = $slugify.Invoke($null, @($p.Name))
    $entryLower = $slug.ToLowerInvariant()
    foreach ($sfx in @("", "_outline")) {
        $res = "bellbound.Assets.potions.$entryLower$sfx.png"
        if (-not $resNames.Contains($res)) { Write-Host "FAIL  Missing potion asset $res"; $fail = 1 }
    }
    if (-not $tables["potions"].ContainsKey("$slug.title") -or -not $tables["potions"].ContainsKey("$slug.description")) {
        Write-Host "FAIL  Missing loc keys for potion $slug"
        $fail = 1
    }
}
foreach ($pw in $powers) {
    $slug = $slugify.Invoke($null, @($pw.Name))
    $entryLower = $slug.ToLowerInvariant()
    $res = "bellbound.Assets.powers.$entryLower.png"
    if (-not $resNames.Contains($res)) { Write-Host "FAIL  Missing power asset $res"; $fail = 1 }
    if (-not $tables["powers"].ContainsKey("$slug.title") -or -not $tables["powers"].ContainsKey("$slug.description") -or -not $tables["powers"].ContainsKey("$slug.smartDescription")) {
        Write-Host "FAIL  Missing loc keys for power $slug"
        $fail = 1
    }
}

# Check BellboundCardPool exact membership (91 unique cards, no Ballast)
$poolSrc = [IO.File]::ReadAllText((Join-Path $root "bellbound/Models/BellboundCardPool.cs"))
$poolMatches = [regex]::Matches($poolSrc, 'ModelDb\.Card<([^>]+)>\(\)') | ForEach-Object { $_.Groups[1].Value }
$uniquePool = $poolMatches | Select-Object -Unique
if ($poolMatches.Count -ne 91 -or $uniquePool.Count -ne 91 -or ($poolMatches -contains "Ballast")) {
    Write-Host "FAIL  BellboundCardPool expected 91 unique cards (found $($poolMatches.Count) / unique $($uniquePool.Count))"
    $fail = 1
}

# Check card rarity & type breakdown by instantiating cards safely
$byRarity = @{}; $byType = @{}; $mpCount = 0
foreach ($c in $cards) {
    $inst = [Activator]::CreateInstance($c)
    $r = $inst.Rarity.ToString(); $ty = $inst.Type.ToString()
    if ($r -eq "Token") { continue }
    $byRarity[$r] = [int]$byRarity[$r] + 1
    $byType[$ty] = [int]$byType[$ty] + 1
    if ($inst.MultiplayerConstraint.ToString() -eq "MultiplayerOnly") { $mpCount++ }
}
Write-Host "Pool Breakdown: $($byRarity.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)" } | Join-String -Separator ', ') | MP=$mpCount"
Write-Host "Pool Types:     $($byType.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)" } | Join-String -Separator ', ')"

if ($byRarity["Basic"] -ne 4 -or $byRarity["Common"] -ne 20 -or $byRarity["Uncommon"] -ne 38 -or $byRarity["Rare"] -ne 27 -or $byRarity["Ancient"] -ne 2 -or $mpCount -ne 5) {
    Write-Host "FAIL  Card quota mismatch!"
    $fail = 1
}

# Check CompiledReferences.FindUnresolved on bellbound.dll
$compRefType = $bbAsm.GetType("Bellbound.Runtime.CompiledReferences")
$findUnres = $compRefType.GetMethod("FindUnresolved", [System.Reflection.BindingFlags]::Static -bor [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Public)
$unresolved = $findUnres.Invoke($null, @($bbAsm))
if ($unresolved.Count -gt 0) {
    Write-Host "FAIL  CompiledReferences unresolved: $($unresolved -join '; ')"
    $fail = 1
} else {
    Write-Host "PASS  CompiledReferences verified (0 unresolved IL members)"
}

# Check SelectionScreenPrompt loc keys for cards calling SelectionScreenPrompt
foreach ($csFile in Get-ChildItem -Path (Join-Path $root "bellbound/Cards") -Filter "*.cs") {
    $txt = [IO.File]::ReadAllText($csFile.FullName)
    foreach ($cm in [regex]::Matches($txt, 'public sealed class (\w+)\b[^\{]*\{(.*?)(?=\r?\npublic sealed class |\z)', 'Singleline')) {
        $cname = $cm.Groups[1].Value
        $cbody = $cm.Groups[2].Value
        if ($cbody -match 'SelectionScreenPrompt') {
            $cslug = $slugify.Invoke($null, @($cname))
            if (-not $tables["cards"].ContainsKey("$cslug.selectionScreenPrompt")) {
                Write-Host "FAIL  Missing selectionScreenPrompt loc key for $cslug"
                $fail = 1
            }
        }
    }
}

# Verify balanced SmartFormat braces & BBCode brackets across every BellboundLocalization entry
foreach ($tblKv in $tables.GetEnumerator()) {
    foreach ($entryKv in $tblKv.Value.GetEnumerator()) {
        $v = $entryKv.Value
        $depth = 0
        for ($i = 0; $i -lt $v.Length; $i++) {
            if ($v[$i] -eq '{') { $depth++ }
            elseif ($v[$i] -eq '}') {
                $depth--
                if ($depth -lt 0) { Write-Host "FAIL  Unmatched '}' in $($tblKv.Key)::$($entryKv.Key)"; $fail = 1; break }
            }
        }
        if ($depth -ne 0) { Write-Host "FAIL  Unbalanced '{' in $($tblKv.Key)::$($entryKv.Key)"; $fail = 1 }
    }
}

# 3. Validate all localization templates via STS2 LocValidator & SmartFormatter
$lmType = $sts2Asm.GetType("MegaCrit.Sts2.Core.Localization.LocManager")
$lvType = $sts2Asm.GetType("MegaCrit.Sts2.Core.Localization.LocValidator")
$valMethod = $lvType.GetMethod("ValidateFormatString", [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::Static)
$locMgr = [System.Runtime.Serialization.FormatterServices]::GetUninitializedObject($lmType)
$lmType.GetMethod("LoadLocFormatters", [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Instance).Invoke($locMgr, @())
$sfField = $lmType.GetField("_smartFormatter", [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Instance -bor [System.Reflection.BindingFlags]::Static)
$sf = $sfField.GetValue($locMgr)

$locValErrs = 0
foreach ($tblKv in $tables.GetEnumerator()) {
    foreach ($entryKv in $tblKv.Value.GetEnumerator()) {
        $vArgs = @($entryKv.Value, $null)
        $ok = $valMethod.Invoke($null, $vArgs)
        if (-not $ok) {
            Write-Host "FAIL  LocValidator [$($tblKv.Key).$($entryKv.Key)]: $($vArgs[1])"
            $locValErrs++
            $fail = 1
        }
    }
}

$ifUpType = $sts2Asm.GetType("MegaCrit.Sts2.Core.Localization.DynamicVars.IfUpgradedVar")
$upEnum = $sts2Asm.GetType("MegaCrit.Sts2.Core.Localization.UpgradeDisplay")
$sfFailures = 0

foreach ($c in $cards) {
    $inst = [Activator]::CreateInstance($c, $true)
    $slug = $slugify.Invoke($null, @($c.Name))
    $desc = $tables["cards"]["$slug.description"]
    # Also exercise CalculatedVar.WithMultiplier when Owner == null
    foreach ($dv in $inst.DynamicVars.Values) {
        if ($dv -is [MegaCrit.Sts2.Core.Localization.DynamicVars.CalculatedVar]) {
            [void]$dv.Calculate($null)
        }
    }
    foreach ($inCombat in @($false, $true)) {
        foreach ($upState in @("Normal", "Upgraded", "UpgradePreview")) {
            $d = New-Object "System.Collections.Generic.Dictionary[string, object]"
            $d["InCombat"] = $inCombat
            $d["energyPrefix"] = "defect"
            $d["IfUpgraded"] = [Activator]::CreateInstance($ifUpType, @([Enum]::Parse($upEnum, $upState)))
            foreach ($k in $inst.DynamicVars.Keys) { $d[$k] = $inst.DynamicVars[$k] }
            try {
                $out = $sf.Format($desc, $d)
                if ($out -match "\{|\}") {
                    Write-Host "FAIL  Stray brace formatting $($c.Name) (inCombat=$inCombat up=$upState): $out"
                    $sfFailures++
                    $fail = 1
                }
            } catch {
                $msg = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
                Write-Host "FAIL  SmartFormat $($c.Name) (inCombat=$inCombat up=$upState): $msg"
                $sfFailures++
                $fail = 1
            }
        }
    }
}

foreach ($spec in @(
    @($relics, "relics", @("description")),
    @($powers, "powers", @("description", "smartDescription")),
    @($potions, "potions", @("description"))
)) {
    foreach ($mType in $spec[0]) {
        $inst = [Activator]::CreateInstance($mType, $true)
        $slug = $slugify.Invoke($null, @($mType.Name))
        foreach ($suf in $spec[2]) {
            $desc = $tables[$spec[1]]["$slug.$suf"]
            $d = New-Object "System.Collections.Generic.Dictionary[string, object]"
            $d["energyPrefix"] = "defect"
            $d["Amount"] = 3
            foreach ($k in $inst.DynamicVars.Keys) { $d[$k] = $inst.DynamicVars[$k] }
            try {
                $out = $sf.Format($desc, $d)
                if ($out -match "\{|\}") {
                    Write-Host "FAIL  Stray brace formatting $($mType.Name).$suf : $out"
                    $sfFailures++
                    $fail = 1
                }
            } catch {
                $msg = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
                Write-Host "FAIL  SmartFormat $($mType.Name).$suf : $msg"
                $sfFailures++
                $fail = 1
            }
        }
    }
}
Write-Host "PASS  LocValidator ($locValErrs errors) & SmartFormatter ($sfFailures failures across 92 cards / 9 relics / 23 powers / 3 potions)"

# 4. Audit every base.DynamicVars.<Prop> and base.DynamicVars["<Key>"] reference against declared CanonicalVars
$dvsType = $sts2Asm.GetType("MegaCrit.Sts2.Core.Localization.DynamicVars.DynamicVarSet")
$propKeyMap = @{}
foreach ($prop in $dvsType.GetProperties([System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::Instance)) {
    $gm = $prop.GetGetMethod()
    if (-not $gm) { continue }
    $mb = $gm.GetMethodBody()
    if (-not $mb) { continue }
    $il = $mb.GetILAsByteArray()
    for ($i = 0; $i -lt $il.Length - 4; $i++) {
        if ($il[$i] -eq 0x72) {
            $propKeyMap[$prop.Name] = $gm.Module.ResolveString([BitConverter]::ToInt32($il, $i + 1))
            break
        }
    }
}

$modelVarKeys = @{}
foreach ($mType in ($cards + $relics + $potions + $powers)) {
    $inst = [Activator]::CreateInstance($mType, $true)
    $set = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($k in $inst.DynamicVars.Keys) { [void]$set.Add($k) }
    $modelVarKeys[$mType.Name] = $set
}

$dvBugs = 0
foreach ($csFile in Get-ChildItem -Path (Join-Path $root "bellbound") -Recurse -Filter "*.cs") {
    $txt = [IO.File]::ReadAllText($csFile.FullName)
    foreach ($cm in [regex]::Matches($txt, 'public sealed class (\w+)\b[^\{]*\{(.*?)(?=\r?\npublic sealed class |\z)', 'Singleline')) {
        $cname = $cm.Groups[1].Value
        $cbody = $cm.Groups[2].Value
        if (-not $modelVarKeys.ContainsKey($cname)) { continue }
        $declared = $modelVarKeys[$cname]
        foreach ($dm in [regex]::Matches($cbody, 'base\.DynamicVars\.([A-Za-z0-9_]+)\b')) {
            $pName = $dm.Groups[1].Value
            if ($pName -in @("ContainsKey", "Keys", "Values", "TryGetValue")) { continue }
            $expectedKey = $propKeyMap[$pName]
            if (-not $expectedKey -or -not $declared.Contains($expectedKey)) {
                Write-Host "FAIL  ${cname}: base.DynamicVars.$pName expects key '$expectedKey', declared: $(($declared | Sort-Object) -join ', ')"
                $dvBugs++
                $fail = 1
            }
        }
        foreach ($im in [regex]::Matches($cbody, 'base\.DynamicVars\["([^"]+)"\]')) {
            $kName = $im.Groups[1].Value
            if (-not $declared.Contains($kName)) {
                Write-Host "FAIL  ${cname}: base.DynamicVars[`"$kName`"] missing, declared: $(($declared | Sort-Object) -join ', ')"
                $dvBugs++
                $fail = 1
            }
        }
    }
}
Write-Host "PASS  DynamicVars key audit ($dvBugs mismatch(es) across all models)"

if ($fail -ne 0) { throw "Bellbound verification failed." }
Write-Host "ALL BELLBOUND INVARIANTS PASSED"
