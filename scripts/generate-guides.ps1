# Generates trainmode/Data/GeneratedGuideData.cs from sts2.dll using ICSharpCode.Decompiler.
# Extracts non-attack move effects (blocks, powers, status/curse cards, heals, summons,
# stuns, escapes), conditional branch predicates, starting powers, and event option summaries
# for every concrete MonsterModel and EventModel in sts2.dll.
[CmdletBinding()]
param(
    [string]$DllPath
)

$ErrorActionPreference = "Stop"
$scriptDir = $PSScriptRoot
$root = Split-Path -Parent $scriptDir

if (-not $DllPath) {
    if ($env:STS2_DLL) {
        $DllPath = $env:STS2_DLL
    } elseif ($IsLinux -eq $true) {
        $DllPath = Join-Path $HOME ".local/share/Steam/steamapps/common/Slay the Spire 2/data_sts2_linuxbsd_x86_64/sts2.dll"
    } else {
        $DllPath = "C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64\sts2.dll"
    }
}

if (-not (Test-Path $DllPath)) {
    throw "sts2.dll not found at '$DllPath'. Set STS2_DLL or pass -DllPath."
}

$decompilerDll = Get-ChildItem -Path (Join-Path $HOME ".nuget/packages/icsharpcode.decompiler") -Filter "ICSharpCode.Decompiler.dll" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "netstandard2\.0" } |
    Sort-Object FullName -Descending |
    Select-Object -First 1

if (-not $decompilerDll) {
    throw "ICSharpCode.Decompiler.dll not found under ~/.nuget/packages/icsharpcode.decompiler (run dotnet restore first)."
}

Add-Type -Path $decompilerDll.FullName
$dec = [ICSharpCode.Decompiler.CSharp.CSharpDecompiler]::new($DllPath, [ICSharpCode.Decompiler.DecompilerSettings]::new())
$ts = $dec.TypeSystem

function Escape-CSharp([string]$s) {
    if ($null -eq $s) { return "" }
    return $s.Replace("\", "\\").Replace('"', '\"').Replace("`r", "").Replace("`n", " ")
}

function Clean-Name([string]$raw) {
    if ([string]::IsNullOrWhiteSpace($raw)) { return $raw }
    $s = $raw -replace "(Power|Card|Relic|Potion|Encounter|Event)$", ""
    $s = [regex]::Replace($s, "([a-z0-9])([A-Z])", '$1 $2').Trim()
    if ($s.Length -gt 0) {
        $s = [char]::ToUpperInvariant($s[0]).ToString() + $s.Substring(1)
    }
    return $s
}

function Resolve-SymbolMap([string]$src) {
    $map = @{}
    foreach ($m in [regex]::Matches($src, 'private\s+(?:const|static\s+readonly)\s+int\s+(_?\w+)\s*=\s*(\d+)\s*;')) {
        $map[$m.Groups[1].Value] = $m.Groups[2].Value
    }
    foreach ($m in [regex]::Matches($src, '(?:private|public|protected)\s+(?:static\s+)?int\s+(\w+)\s*=>\s*(\d+)\s*;')) {
        $map[$m.Groups[1].Value] = $m.Groups[2].Value
    }
    foreach ($m in [regex]::Matches($src, '(?:private|public|protected)\s+(?:static\s+)?int\s+(\w+)\s*=>\s*AscensionHelper\.GetValueIfAscension\([^,]+,\s*(\d+),\s*(\d+)\)\s*;')) {
        $asc = $m.Groups[2].Value
        $norm = $m.Groups[3].Value
        if ($asc -eq $norm) {
            $map[$m.Groups[1].Value] = $norm
        } else {
            $map[$m.Groups[1].Value] = "$norm (Asc:$asc)"
        }
    }
    foreach ($m in [regex]::Matches($src, 'private\s+const\s+string\s+(_?\w+)\s*=\s*"([^"]+)"\s*;')) {
        $map[$m.Groups[1].Value] = $m.Groups[2].Value
    }
    # CanonicalVars (GoldVar, HealVar, MaxHpVar, HpLossVar, DamageVar, DynamicVar)
    foreach ($m in [regex]::Matches($src, 'new\s+(Gold|Heal|MaxHp|HpLoss|Damage|Cards|Energy|Block)Var\(\s*([0-9\.]+)m?\s*\)')) {
        $vName = $m.Groups[1].Value
        if (-not $map.ContainsKey($vName)) { $map[$vName] = $m.Groups[2].Value }
    }
    foreach ($m in [regex]::Matches($src, 'new\s+(?:Dynamic|Int|String)Var\(\s*"([^"]+)"\s*,\s*([0-9\.]+)m?\s*\)')) {
        $vName = $m.Groups[1].Value
        if (-not $map.ContainsKey($vName)) { $map[$vName] = $m.Groups[2].Value }
    }
    return $map
}

function Resolve-Expr([string]$expr, [hashtable]$symMap) {
    $e = $expr.Trim()
    $e = $e -replace 'm$', ''
    $e = $e -replace 'f$', ''
    $e = $e -replace '\(decimal\)', ''
    $e = $e -replace '\(int\)', ''
    $e = $e -replace 'base\.DynamicVars\.([A-Za-z0-9_]+)\.(?:IntValue|BaseValue)', '$1'
    $e = $e -replace 'base\.DynamicVars\["([^"]+)"\]\.(?:IntValue|BaseValue)', '$1'
    if ($symMap.ContainsKey($e)) { return $symMap[$e] }
    foreach ($k in $symMap.Keys) {
        if ($e -match "\b$([regex]::Escape($k))\b") {
            $e = $e -replace "\b$([regex]::Escape($k))\b", $symMap[$k]
        }
    }
    if ($e -match 'AscensionHelper\.GetValueIfAscension\([^,]+,\s*([^,]+),\s*([^)]+)\)') {
        return "$($Matches[2].Trim()) (Asc:$($Matches[1].Trim()))"
    }
    return ($e -replace '\s+', ' ').Trim()
}

function Split-Methods([string]$src) {
    $methods = @{}
    $lines = $src -split "`r?`n"
    $curName = $null
    $depth = 0
    $buf = [System.Collections.Generic.List[string]]::new()
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]
        if ($null -eq $curName) {
            if ($line -match '^\t(?:public|private|protected|internal)\s+(?:static\s+)?(?:override\s+)?(?:async\s+)?[A-Za-z0-9_<>\[\]\?,\.\s()]+\s+([A-Za-z0-9_]+)\s*\(') {
                $cand = $Matches[1]
                # Make sure it's a method (has opening brace nearby, not => property or abstract)
                $j = $i
                while ($j -lt $lines.Length -and $lines[$j] -notmatch '\{' -and $lines[$j] -notmatch '=>|;') { $j++ }
                if ($j -lt $lines.Length -and $lines[$j] -match '\{') {
                    $curName = $cand
                    $buf.Clear()
                    $depth = 0
                }
            }
        }
        if ($null -ne $curName) {
            $buf.Add($line)
            $opens = ([regex]::Matches($line, '\{')).Count
            $closes = ([regex]::Matches($line, '\}')).Count
            $depth += $opens - $closes
            if ($depth -le 0 -and $line -match '\}') {
                $key = $curName
                if ($methods.ContainsKey($key)) {
                    $methods[$key] = $methods[$key] + "`n" + ($buf -join "`n")
                } else {
                    $methods[$key] = $buf -join "`n"
                }
                $curName = $null
            }
        }
    }
    return $methods
}

function Extract-MethodEffects([string]$body, [hashtable]$symMap, [bool]$isMonster) {
    $effects = [System.Collections.Generic.List[string]]::new()
    if ([string]::IsNullOrWhiteSpace($body)) { return $effects }

    # Block gained
    foreach ($m in [regex]::Matches($body, 'CreatureCmd\.GainBlock\(([^,]+),\s*([^,]+),')) {
        $target = $m.Groups[1].Value.Trim()
        $amt = Resolve-Expr $m.Groups[2].Value $symMap
        $who = if ($target -match 'base\.Creature|this\.Creature') { "Self" } elseif ($target -match 'targets|Owner') { "Player" } else { "Target" }
        $effects.Add("Block +$amt ($who)")
    }

    # Powers applied
    foreach ($m in [regex]::Matches($body, 'PowerCmd\.Apply<([A-Za-z0-9_]+)>\([^,]+,\s*([^,]+),\s*([^,]+),')) {
        $pName = Clean-Name $m.Groups[1].Value
        $target = $m.Groups[2].Value.Trim()
        $amt = Resolve-Expr $m.Groups[3].Value $symMap
        $who = if ($target -match 'base\.Creature|this\.Creature|monster') { "Self" } elseif ($target -match 'targets|target|player|Owner') { "Player" } else { "All/Target" }
        if ($isMonster) {
            $effects.Add("$pName $amt -> $who")
        } else {
            $effects.Add("$pName $amt")
        }
    }
    foreach ($m in [regex]::Matches($body, 'PowerCmd\.Apply\([^,]+,\s*([a-zA-Z0-9_]+),\s*([^,]+),\s*([^,]+),')) {
        $pVar = $m.Groups[1].Value
        if ($pVar -notmatch '^<') {
            $target = $m.Groups[2].Value.Trim()
            $amt = Resolve-Expr $m.Groups[3].Value $symMap
            $who = if ($target -match 'base\.Creature') { "Self" } else { "Target" }
            $effects.Add((Clean-Name $pVar) + " $amt -> $who")
        }
    }

    # Status / Curse / Card additions
    foreach ($m in [regex]::Matches($body, 'CardPileCmd\.AddToCombatAndPreview<([A-Za-z0-9_]+)>\(([^,]+),\s*PileType\.([A-Za-z]+),\s*([^,]+),')) {
        $card = Clean-Name $m.Groups[1].Value
        $pile = $m.Groups[3].Value
        $cnt = Resolve-Expr $m.Groups[4].Value $symMap
        $effects.Add("Add $cnt $card -> $pile")
    }
    foreach ($m in [regex]::Matches($body, 'CardPileCmd\.AddCurseToDeck<([A-Za-z0-9_]+)>')) {
        $effects.Add("Curse: " + (Clean-Name $m.Groups[1].Value))
    }
    foreach ($m in [regex]::Matches($body, 'CreateCard<([A-Za-z0-9_]+)>')) {
        $c = Clean-Name $m.Groups[1].Value
        if ($body -match 'AddGeneratedCardToCombat|AddToCombat|PileType\.(Draw|Discard|Hand)') {
            $effects.Add("Card: $c")
        }
    }

    # Heal
    foreach ($m in [regex]::Matches($body, 'CreatureCmd\.Heal\(([^,]+),\s*([^,\)]+)')) {
        $target = $m.Groups[1].Value.Trim()
        $amt = Resolve-Expr $m.Groups[2].Value $symMap
        $who = if ($target -match 'base\.Creature') { "Self" } elseif ($target -match 'targets|Owner') { "Player" } else { "Target" }
        $effects.Add("Heal $amt ($who)")
    }

    # Damage (when not already obvious or in events)
    if (-not $isMonster) {
        foreach ($m in [regex]::Matches($body, 'CreatureCmd\.Damage\([^,]+,\s*[^,]+,\s*([^,]+),')) {
            $amt = Resolve-Expr $m.Groups[1].Value $symMap
            $effects.Add("Take $amt damage")
        }
        foreach ($m in [regex]::Matches($body, 'GainMaxHp\([^,]+,\s*([^,\)]+)')) {
            $effects.Add("Max HP +" + (Resolve-Expr $m.Groups[1].Value $symMap))
        }
        foreach ($m in [regex]::Matches($body, 'CreatureCmd\.LoseMaxHp\([^,]+,\s*[^,]+,\s*([^,\)]+)')) {
            $effects.Add("Max HP -" + (Resolve-Expr $m.Groups[1].Value $symMap))
        }
        foreach ($m in [regex]::Matches($body, 'PlayerCmd\.GainGold\(([^,]+),')) {
            $effects.Add("Gold +" + (Resolve-Expr $m.Groups[1].Value $symMap))
        }
        foreach ($m in [regex]::Matches($body, 'PlayerCmd\.LoseGold\(([^,]+),')) {
            $effects.Add("Gold -" + (Resolve-Expr $m.Groups[1].Value $symMap))
        }
        foreach ($m in [regex]::Matches($body, 'RelicCmd\.Obtain<([A-Za-z0-9_]+)>')) {
            $effects.Add("Relic: " + (Clean-Name $m.Groups[1].Value))
        }
        foreach ($m in [regex]::Matches($body, 'RelicCmd\.Obtain\(([^,\)]+)')) {
            $arg = $m.Groups[1].Value.Trim()
            if ($arg -notmatch '^<') { $effects.Add("Obtain Relic") }
        }
        foreach ($m in [regex]::Matches($body, 'CardCmd\.Upgrade')) { $effects.Add("Upgrade Card") }
        foreach ($m in [regex]::Matches($body, 'RemoveFromDeck|FromDeckForRemoval')) { $effects.Add("Remove Card") }
        foreach ($m in [regex]::Matches($body, 'TransformToRandom|TransformTo<|FromDeckForTransformation')) { $effects.Add("Transform Card") }
        foreach ($m in [regex]::Matches($body, 'CardCmd\.Enchant<([A-Za-z0-9_]+)>')) { $effects.Add("Enchant: " + (Clean-Name $m.Groups[1].Value)) }
        foreach ($m in [regex]::Matches($body, 'PotionCmd\.TryToProcure|CreateRandomPotion|OfferCustom.*Potion')) { $effects.Add("Gain Potion") }
        if ($body -match 'EnterCombatWithoutExitingEvent') { $effects.Add("Starts Combat") }
    } else {
        # Monster-specific specials: summon, escape, steal, stun, split
        if ($body -match 'CreatureCmd\.Add<([A-Za-z0-9_]+)>') {
            foreach ($m in [regex]::Matches($body, 'CreatureCmd\.Add<([A-Za-z0-9_]+)>')) {
                $effects.Add("Summon " + (Clean-Name $m.Groups[1].Value))
            }
        }
        if ($body -match 'CreatureCmd\.Escape') { $effects.Add("Escapes combat") }
        if ($body -match 'CreatureCmd\.Stun') { $effects.Add("Self-Stun") }
        if ($body -match 'await Steal\(\)') { $effects.Add("Steals Gold (Thievery)") }
        if ($body -match 'SplitMove|Spawn.*Slime|CreatureCmd\.Kill\(base\.Creature') {
            if ($body -match 'Split') { $effects.Add("Splits") }
        }
    }

    # Deduplicate preserving order
    $unique = [System.Collections.Generic.List[string]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($ef in $effects) {
        if ($seen.Add($ef)) { $unique.Add($ef) }
    }
    return $unique
}

# --- Extract all top-level concrete Monsters ---
$monsterTypes = @($ts.MainModule.TypeDefinitions |
    Where-Object { $_.Namespace -eq "MegaCrit.Sts2.Core.Models.Monsters" -and -not $_.IsAbstract -and -not $_.DeclaringType } |
    Sort-Object Name)

$monsterRecords = [System.Collections.Generic.List[object]]::new()
foreach ($td in $monsterTypes) {
    $src = $dec.DecompileTypeAsString($td.FullTypeName)
    $symMap = Resolve-SymbolMap $src
    $methods = Split-Methods $src

    $startPowers = [System.Collections.Generic.List[string]]::new()
    if ($methods.ContainsKey("AfterAddedToRoom")) {
        foreach ($ef in (Extract-MethodEffects $methods["AfterAddedToRoom"] $symMap $true)) {
            $startPowers.Add($ef)
        }
    }

    # Map MoveState var/id -> callback method
    $moves = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    $branches = [System.Collections.Generic.List[string]]::new()
    if ($methods.ContainsKey("GenerateMoveStateMachine")) {
        $gm = $methods["GenerateMoveStateMachine"]

        # Track MoveState variable -> StateId mapping for branch targets
        $varToStateId = @{}
        foreach ($m in [regex]::Matches($gm, '(?:MoveState\s+)?([A-Za-z0-9_]+)\s*=\s*new\s+MoveState\(\s*([^,]+),\s*([A-Za-z0-9_]+)\s*,?')) {
            $varName = $m.Groups[1].Value
            $rawId = $m.Groups[2].Value.Trim()
            if ($rawId -match '^"([^"]+)"$') {
                $moveId = $Matches[1]
            } elseif ($symMap.ContainsKey($rawId)) {
                $moveId = $symMap[$rawId]
            } else {
                $moveId = $rawId.Trim('"')
            }
            $cbName = $m.Groups[3].Value.Trim()
            $varToStateId[$varName] = $moveId

            $notes = [System.Collections.Generic.List[string]]::new()
            if ($methods.ContainsKey($cbName)) {
                foreach ($ef in (Extract-MethodEffects $methods[$cbName] $symMap $true)) {
                    $notes.Add($ef)
                }
            }
            $moves[$moveId] = ($notes -join "; ")
        }
        # Also match `new MoveState("ID", Method, ...)` inline without assignment
        foreach ($m in [regex]::Matches($gm, 'new\s+MoveState\(\s*([^,]+),\s*([A-Za-z0-9_]+)\s*,?')) {
            $rawId = $m.Groups[1].Value.Trim()
            $moveId = if ($rawId -match '^"([^"]+)"$') { $Matches[1] } elseif ($symMap.ContainsKey($rawId)) { $symMap[$rawId] } else { $rawId.Trim('"') }
            if (-not $moves.ContainsKey($moveId)) {
                $cbName = $m.Groups[2].Value.Trim()
                $notes = [System.Collections.Generic.List[string]]::new()
                if ($methods.ContainsKey($cbName)) {
                    foreach ($ef in (Extract-MethodEffects $methods[$cbName] $symMap $true)) {
                        $notes.Add($ef)
                    }
                }
                $moves[$moveId] = ($notes -join "; ")
            }
        }

        # Conditional branches
        $branchVarToId = @{}
        foreach ($m in [regex]::Matches($gm, '([A-Za-z0-9_]+)\s*=\s*(?:\([^)]+\))?\s*\(?(?:[A-Za-z0-9_.]+\s*=\s*)?new\s+ConditionalBranchState\(\s*"([^"]+)"\s*\)')) {
            $branchVarToId[$m.Groups[1].Value] = $m.Groups[2].Value
        }
        foreach ($m in [regex]::Matches($gm, '([A-Za-z0-9_]+)\.AddState\(\s*([A-Za-z0-9_]+)\s*,\s*\(\)\s*=>\s*([^\)]+)\)\s*;')) {
            $bVar = $m.Groups[1].Value
            $bId = if ($branchVarToId.ContainsKey($bVar)) { $branchVarToId[$bVar] } else { $bVar }
            $tgtVar = $m.Groups[2].Value
            $tgtId = if ($varToStateId.ContainsKey($tgtVar)) { $varToStateId[$tgtVar] } else { $tgtVar }
            $cond = ($m.Groups[3].Value -replace 'base\.', '' -replace '\s+', ' ').Trim()
            $branches.Add("$bId -> $tgtId when $cond")
        }
    }

    $monsterRecords.Add([PSCustomObject]@{
        ClassName = $td.Name
        StartPowers = $startPowers.ToArray()
        Moves = $moves
        Branches = $branches.ToArray()
    })
}

# --- Extract all top-level concrete Events ---
$eventTypes = @($ts.MainModule.TypeDefinitions |
    Where-Object { $_.Namespace -eq "MegaCrit.Sts2.Core.Models.Events" -and -not $_.IsAbstract -and -not $_.DeclaringType } |
    Sort-Object Name)

$eventRecords = [System.Collections.Generic.List[object]]::new()
foreach ($td in $eventTypes) {
    $src = $dec.DecompileTypeAsString($td.FullTypeName)
    $symMap = Resolve-SymbolMap $src
    $methods = Split-Methods $src

    $encClass = ""
    if ($src -match 'CanonicalEncounter\s*=>\s*ModelDb\.Encounter<([A-Za-z0-9_]+)>\(\)') {
        $encClass = $Matches[1]
    } elseif ($src -match 'EnterCombatWithoutExitingEvent<([A-Za-z0-9_]+)>') {
        $encClass = $Matches[1]
    } elseif ($src -match 'ModelDb\.Encounter<([A-Za-z0-9_]+)>\(\)') {
        $encClass = $Matches[1]
    }

    $isAllowedSummary = ""
    if ($methods.ContainsKey("IsAllowed")) {
        $al = ($methods["IsAllowed"] -replace 'public override bool IsAllowed\([^\)]*\)\s*\{', '' -replace '\}$', '' -replace '\s+', ' ').Trim()
        $al = $al -replace 'return\s+', '' -replace ';$', '' -replace 'base\.', ''
        if ($al.Length -gt 140) { $al = $al.Substring(0, 137) + "..." }
        $isAllowedSummary = $al
    }

    $options = [System.Collections.Generic.List[string]]::new()
    if ($methods.ContainsKey("GenerateInitialOptions")) {
        $gi = $methods["GenerateInitialOptions"]
        foreach ($m in [regex]::Matches($gi, 'new\s+EventOption\(\s*this\s*,\s*([A-Za-z0-9_]+)\s*,\s*(?:"([^"]+)"|[^,\)]+)')) {
            $cb = $m.Groups[1].Value
            $optKey = $m.Groups[2].Value
            $shortOpt = if ($optKey) { ($optKey -split '\.')[-1] } else { $cb }
            $efs = if ($methods.ContainsKey($cb)) { Extract-MethodEffects $methods[$cb] $symMap $false } else { [System.Collections.Generic.List[string]]::new() }
            $efText = if ($efs.Count -gt 0) { $efs -join ", " } else { "See option description" }
            $options.Add("$shortOpt`: $efText")
        }
    }

    $eventRecords.Add([PSCustomObject]@{
        ClassName = $td.Name
        EncounterClass = $encClass
        IsAllowed = $isAllowedSummary
        Options = $options.ToArray()
    })
}

# --- Emit trainmode/Data/GeneratedGuideData.cs ---
$outDir = Join-Path (Join-Path $root "trainmode") "Data"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outPath = Join-Path $outDir "GeneratedGuideData.cs"

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine("// <auto-generated by scripts/generate-guides.ps1 against sts2.dll — do not edit by hand>")
[void]$sb.AppendLine("#nullable enable")
[void]$sb.AppendLine("using System;")
[void]$sb.AppendLine("using System.Collections.Generic;")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("namespace TrainMode.Data;")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("internal sealed record MonsterStaticGuide(")
[void]$sb.AppendLine("    string ClassName,")
[void]$sb.AppendLine("    string[] StartingPowers,")
[void]$sb.AppendLine("    Dictionary<string, string> MoveDetails,")
[void]$sb.AppendLine("    string[] BranchConditions);")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("internal sealed record EventStaticGuide(")
[void]$sb.AppendLine("    string ClassName,")
[void]$sb.AppendLine("    string EncounterClass,")
[void]$sb.AppendLine("    string IsAllowedSummary,")
[void]$sb.AppendLine("    string[] OptionSummaries);")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("internal static class GeneratedGuideData")
[void]$sb.AppendLine("{")
[void]$sb.AppendLine("    internal static readonly Dictionary<string, MonsterStaticGuide> Monsters = new(StringComparer.Ordinal)")
[void]$sb.AppendLine("    {")
function Format-StringArray([string[]]$items) {
    if ($null -eq $items -or $items.Length -eq 0) { return "Array.Empty<string>()" }
    return "new[] { " + (($items | ForEach-Object { '"' + (Escape-CSharp $_) + '"' }) -join ", ") + " }"
}

foreach ($mr in $monsterRecords) {
    $sp = Format-StringArray $mr.StartPowers
    $bc = Format-StringArray $mr.Branches
    $mvParts = [System.Collections.Generic.List[string]]::new()
    foreach ($kv in $mr.Moves.GetEnumerator()) {
        $mvParts.Add('["' + (Escape-CSharp $kv.Key) + '"] = "' + (Escape-CSharp $kv.Value) + '"')
    }
    $mv = $mvParts -join ", "
    [void]$sb.AppendLine("        [`"$($mr.ClassName)`"] = new MonsterStaticGuide(`"$($mr.ClassName)`", $sp, new Dictionary<string, string>(StringComparer.Ordinal) { $mv }, $bc),")
}
[void]$sb.AppendLine("    };")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("    internal static readonly Dictionary<string, EventStaticGuide> Events = new(StringComparer.Ordinal)")
[void]$sb.AppendLine("    {")
foreach ($er in $eventRecords) {
    $opts = Format-StringArray $er.Options
    [void]$sb.AppendLine("        [`"$($er.ClassName)`"] = new EventStaticGuide(`"$($er.ClassName)`", `"$($er.EncounterClass)`", `"$(Escape-CSharp $er.IsAllowed)`", $opts),")
}
[void]$sb.AppendLine("    };")
[void]$sb.AppendLine("}")

[IO.File]::WriteAllText($outPath, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
Write-Host "Generated $outPath : $($monsterRecords.Count) monsters, $($eventRecords.Count) events"
