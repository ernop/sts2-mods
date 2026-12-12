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
    foreach ($m in [regex]::Matches($src, 'new\s+(Gold|Heal|MaxHp|HpLoss|Damage|Cards|Energy|Block)Var\(\s*([0-9\.]+)m?\s*[,\)]')) {
        $vName = $m.Groups[1].Value
        if (-not $map.ContainsKey($vName)) { $map[$vName] = $m.Groups[2].Value }
    }
    foreach ($m in [regex]::Matches($src, 'new\s+(?:Dynamic|Int|Gold|Heal|MaxHp|HpLoss|Damage|Cards|Energy|Block)Var\(\s*"([^"]+)"\s*,\s*([0-9\.]+)m?\s*[,\)]')) {
        $vName = $m.Groups[1].Value
        if (-not $map.ContainsKey($vName)) { $map[$vName] = $m.Groups[2].Value }
    }
    return $map
}

function Resolve-Expr([string]$expr, [hashtable]$symMap) {
    $e = $expr.Trim()
    $e = $e -replace '(?<=\d)[mf]$', ''
    $e = $e -replace '\(decimal\)', ''
    $e = $e -replace '\(int\)', ''
    $e = $e -replace '\(DamageVar\)', ''
    $e = $e -replace 'base\.DynamicVars\.([A-Za-z0-9_]+)(?:\.(?:IntValue|BaseValue))?', '$1'
    $e = $e -replace 'base\.DynamicVars\["([^"]+)"\](?:\.(?:IntValue|BaseValue))?', '$1'
    if ($e -eq 'targetCreature.MaxHp - targetCreature.CurrentHp') { return 'all missing HP' }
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
    foreach ($m in [regex]::Matches($body, 'CardPileCmd\.AddCursesToDeck\([^;]*?ModelDb\.Card<(\w+)>')) {
        $effects.Add("Curse: " + (Clean-Name $m.Groups[1].Value))
    }
    foreach ($m in [regex]::Matches($body, 'CreateCard<([A-Za-z0-9_]+)>')) {
        $c = Clean-Name $m.Groups[1].Value
        if ($body -match 'AddGeneratedCardToCombat|AddToCombat|PileType\.(Draw|Discard|Hand|Deck)') {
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
            if ($m.Groups[1].Value -eq 'base.Owner.Gold') { $effects.Add("Lose all gold") }
            else { $effects.Add("Gold -" + (Resolve-Expr $m.Groups[1].Value $symMap)) }
        }
        foreach ($m in [regex]::Matches($body, 'RelicCmd\.Obtain<(?:\w+\.)*(\w+)>')) {
            $effects.Add("Relic: " + (Clean-Name $m.Groups[1].Value))
        }
        foreach ($m in [regex]::Matches($body, 'RelicCmd\.Obtain\(([^,\)]+)')) {
            $arg = $m.Groups[1].Value.Trim()
            if ($arg -notmatch '^<') { $effects.Add("Obtain Relic") }
        }
        if ($body -match 'new RelicReward\(') { $effects.Add("Relic reward") }
        if ($body -match 'PotionCmd\.Discard\(') { $effects.Add("Discard potion") }
        foreach ($m in [regex]::Matches($body, 'CardCmd\.Upgrade')) { $effects.Add("Upgrade Card") }
        foreach ($m in [regex]::Matches($body, 'RemoveFromDeck|FromDeckForRemoval')) { $effects.Add("Remove Card") }
        foreach ($m in [regex]::Matches($body, 'TransformToRandom|TransformTo<|FromDeckForTransformation')) { $effects.Add("Transform Card") }
        foreach ($m in [regex]::Matches($body, 'CardCmd\.Enchant<([A-Za-z0-9_]+)>')) { $effects.Add("Enchant: " + (Clean-Name $m.Groups[1].Value)) }
        foreach ($m in [regex]::Matches($body, 'PotionCmd\.TryToProcure|CreateRandomPotion|new PotionReward\(|OfferCustom.*Potion')) { $effects.Add("Gain Potion") }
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
        foreach ($m in [regex]::Matches($gm, '([A-Za-z0-9_]+)\.AddState\(\s*([A-Za-z0-9_]+)\s*,\s*\(\)\s*=>\s*([^;{}\n]+)\)\s*;')) {
            $bVar = $m.Groups[1].Value
            $bId = if ($branchVarToId.ContainsKey($bVar)) { $branchVarToId[$bVar] } else { $bVar }
            $tgtVar = $m.Groups[2].Value
            $tgtId = if ($varToStateId.ContainsKey($tgtVar)) { $varToStateId[$tgtVar] } else { $tgtVar }
            $cond = ($m.Groups[3].Value -replace 'base\.', '' -replace '\s+', ' ').Trim()
            $cond = $cond -replace '\(\(\w+\)Creature\.Monster\)\.', ''
            $cond = $cond -replace '^!Creature\.HasPower<(Asleep|Slumber)Power>\(\)$', 'Awake' -replace '^Creature\.HasPower<(Asleep|Slumber)Power>\(\)$', 'Asleep'
            $cond = $cond -replace '^GetAllyCount\(\) > 0$', 'Has allies' -replace '^GetAllyCount\(\) == 0$', 'Alone'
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

# Canonical zeroes are uninitialized fields. Use the public formula, never run event RNG.
function Resolve-EventVars([string]$src, [hashtable]$vars) {
    foreach ($m in [regex]::Matches($src, 'base\.DynamicVars\.(\w+)\.BaseValue\s*=\s*([^;]+);')) {
        $key = $m.Groups[1].Value
        $expr = $m.Groups[2].Value
        if ($expr -match '^base\.Rng\.NextInt\((\d+), (\d+)\)$') {
            $vars[$key] = '{0}–{1}' -f $Matches[1], ([int]$Matches[2] - 1)
        } elseif ($expr -eq 'base.Owner.Creature.MaxHp - base.Owner.Creature.CurrentHp') {
            $vars[$key] = 'all missing HP'
        } elseif ($expr -match 'Creature\.MaxHp \* (0\.\d+)m') {
            $vars[$key] = "$([double]$Matches[1] * 100)% of max HP"
        } elseif ($expr -eq 'GetHpLoss(base.Owner)' -and $src -match 'player\.Creature\.CurrentHp \* (0\.\d+)m') {
            $vars[$key] = "$([double]$Matches[1] * 100)% of current HP"
        }
    }
    # Some options perturb their canonical amount after the eligibility check.
    foreach ($m in [regex]::Matches($src, 'base\.DynamicVars(?:\.(\w+)|\["(\w+)"\])\.BaseValue ([-+])= \(decimal\)([^;]+);')) {
        $key = $m.Groups[1].Value + $m.Groups[2].Value
        $expr = $m.Groups[4].Value
        if ($expr -notmatch 'base\.Rng\.') { continue }
        if (!$vars.ContainsKey($key)) { throw "Missing base amount for $key" }
        $base = [int]$vars[$key]
        if ($expr -match '^base\.Rng\.NextInt\((-?\d+), (\d+)\)$') {
            $lo = [int]$Matches[1]
            $hi = [int]$Matches[2] - 1
        } elseif ($expr -match '^\(base\.Rng\.NextInt\((\d+)\) - (\d+)\)$') {
            $lo = -[int]$Matches[2]
            $hi = $lo + [int]$Matches[1] - 1
        } elseif ($expr -match '^base\.Rng\.NextFloat\((-?\d+)f, (\d+)f\)$') {
            $lo = [int]$Matches[1]
            $hi = [int]$Matches[2]
        } else {
            throw "Unrecognized random amount $key = $expr"
        }
        if ($m.Groups[3].Value -eq '-') { $lo, $hi = (-$hi), (-$lo) }
        $vars[$key] = '{0}–{1}' -f ($base + $lo), ($base + $hi)
    }
    if ($src -match 'CurrentHpLoss => (\d+) \+ NumberOfHoldOns;') {
        $vars.CurrentHpLoss = "$($Matches[1]) (+1 per repeat)"
    }
    foreach ($m in [regex]::Matches($src, 'int\[\] (_prizeCosts|_prizeDamage) = new int\[\d+\] \{ ([0-9, ]+) \}')) {
        $vars[$m.Groups[1].Value + '[NumberOfDigs]'] = $m.Groups[2].Value.Split(',')[0]
    }
}

# Describe public eligibility checks without evaluating them against a live player.
function Get-EventRequirement([string]$name, [string]$method, [hashtable]$vars) {
    if (!$method) { return "" }
    if ($method -match 'return runState\.Players\.All\(\(Player \w+\) => \w+\.Gold >= (\d+)\);' -and $method -notmatch 'if \(') {
        return "Each player has $($Matches[1])+ gold"
    }
    if ($method -match 'return runState\.Players\.All\(\(Player p\) => p\.Creature\.CurrentHp >= (\d+)\);' -and $method -notmatch 'if \(') {
        return "Each player has $($Matches[1])+ HP"
    }
    switch ($name) {
        Amalgamator         { return 'Each deck has 2 eligible Strikes and 2 Defends' }
        BrainLeech          { return 'Acts 1–2' }
        ByrdonisNest        { return 'No player has an event pet' }
        ColorfulPhilosophers { return 'Each player has 2+ character pools unlocked besides Fool' }
        CrystalSphere       { return 'Act 2 onward, each player has 100+ gold' }
        DenseVegetation     { return "Solo or each player above $($vars.HpLoss) HP" }
        DollRoom            { return 'Act 2' }
        FakeMerchant        { return 'Solo, Act 2 onward, 100+ gold or a Foul Potion' }
        FieldOfManSizedHoles { return 'Each deck has a card eligible for Perfect Fit' }
        GraveOfTheForgotten { return 'Each deck has an eligible card to enchant' }
        JungleMazeAdventure { return "Solo or each player above $($vars.SoloHp) HP" }
        LuminousChoir       { return "Each player has $($vars.Gold)+ gold and a relic available" }
        MorphicGrove        { return 'Each player has 100+ gold and 2 transformable cards' }
        MuseumOfTorture     { return 'Act 2' }
        PotionCourier       { return 'Act 2 onward' }
        PunchOff            { return 'Floor 6 onward' }
        RanwidTheElder      { return 'Act 2 onward, each player has 100+ gold, a potion and an eligible relic' }
        RelicTrader         { return 'Act 2 onward, each player has 5+ eligible relics' }
        RoomFullOfCheese    { return 'Acts 1–2' }
        ShrineOfTheWarlord  { return 'Unavailable with Tanx' }
        SlipperyBridge      { return 'Floor 7 onward, each deck has a removable card' }
        SpiralingWhirlpool  { return 'Each deck has a card eligible for Spiral' }
        StoneOfAllTime      { return 'Act 2, each player has a potion' }
        Symbiote            { return 'Act 2 onward' }
        TeaMaster           { return 'Acts 1–2, each player has 150+ gold' }
        TheFutureOfPotions  { return 'Each player has 2+ potions' }
        TheLegendsWereTrue  { return 'Act 1, each player has 10+ HP and a nonempty deck' }
        ThermaeNonupeipe    { return 'No Nonupeipe, each player has 176+ gold and at most 75% HP' }
        TrashHeap           { return 'Each player has 6+ HP' }
        UnrestSite          { return 'Each player is at or below 70% HP' }
        WarHistorianRepy    { return 'Disabled by the game' }
        WelcomeToWongos     { return 'Act 2, each player has 100+ gold' }
        WoodCarvings        { return 'Each deck has a removable Basic card' }
        WuppyInTrouble      { return 'All players alive, no event pets' }
        ZenWeaver           { return "Each player has $($vars.EmotionalAwarenessCost)+ gold" }
        default             { throw "Review the new IsAllowed condition for $name" }
    }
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

    $isAllowedSummary = Get-EventRequirement $td.Name $methods["IsAllowed"] $symMap
    Resolve-EventVars $src $symMap

    $options = [System.Collections.Generic.List[string]]::new()
    if ($methods.ContainsKey("GenerateInitialOptions")) {
        $gi = $methods["GenerateInitialOptions"]
        foreach ($m in [regex]::Matches($gi, 'new\s+EventOption\(\s*this\s*,\s*([A-Za-z0-9_]+)\s*,\s*(?:"([^"]+)"|[^,\)]+)')) {
            $cb = $m.Groups[1].Value
            $optKey = $m.Groups[2].Value
            $shortOpt = if ($optKey) { ($optKey -split '\.')[-1] } else { $cb }
            if ($cb -eq "null" -or $shortOpt -match '(_LOCKED|^LOCKED)$') { continue }
            if ($gi -match "Func<Task> $cb = (\w+);") { $cb = $Matches[1] }
            $efs = if ($methods.ContainsKey($cb)) { Extract-MethodEffects $methods[$cb] $symMap $false } else { [System.Collections.Generic.List[string]]::new() }
            # Multi-step effects that delegate to another option, helper or reward screen.
            $efText = switch ("$($td.Name).$cb") {
                'AbyssalBaths.Immerse' { "Max HP +$($symMap.MaxHp), take $($symMap.Damage) damage (+1 per repeat)" }
                'Amalgamator.CombineStrikes' { 'Trade 2 Strikes for Ultimate Strike' }
                'Amalgamator.CombineDefends' { 'Trade 2 Defends for Ultimate Defend' }
                'BrainLeech.ShareKnowledge' { "Take 1 of $($symMap.FromCardChoiceCount) cards" }
                'BrainLeech.Rip' { "Take $($symMap.RipHpLoss) damage, Colorless card reward" }
                'DollRoom.ChooseRandom' { 'Random doll' }
                'DollRoom.TakeSomeTime' { "Take $($symMap.TakeTimeHpLoss) damage, choose 1 of 2 dolls" }
                'DollRoom.Examine' { "Take $($symMap.ExamineHpLoss) damage, choose 1 of 3 dolls" }
                'PotionCourier.GrabPotions' { "$($symMap.FoulPotions) Foul Potions" }
                'PotionCourier.Ransack' { 'Random Uncommon potion' }
                'PunchOff.TakeThem' { 'Fight for a relic and potion' }
                'RoomFullOfCheese.Gorge' { 'Choose 2 of 8 Common cards' }
                'StoneOfAllTime.Push' { "Take $($symMap.PushHpLoss) damage, enchant with Vigorous $($symMap.PushVigorousAmount)" }
                'Trial.Accept' { 'Judge a random case' }
                'Trial.Reject' { 'Accept or Double Down to open the abandon run prompt' }
                'WaterloggedScriptorium.PricklySponge' { "Gold -$($symMap.PricklySpongeGold), Steady on $($symMap.Cards) cards" }
                'DenseVegetation.Rest' { 'Rest site heal, then fight' }
                'RoundTeaParty.PickFight' { "Take $($symMap.Damage) damage, obtain relic" }
                'ColossalFlower.ReachDeeper' { "Take $($symMap['_prizeDamage[NumberOfDigs]']) damage to dig deeper" }
                'ThermaeNonupeipe.DrinkWaters' { "Take $($symMap.DrinkHpLoss) damage, $($symMap.DrinkGuiltyCount) Guilty curses, obtain relic" }
                'WuppyInTrouble.HelpImmediately' { "Injury curse, Wuppy ($($symMap.ImmediateWuppyHp) HP)" }
                'WuppyInTrouble.BeCautious' { "Take $($symMap.HpLoss) damage, Wuppy ($($symMap.CautiousWuppyHp) HP)" }
                'ZenWeaver.EmotionalAwareness' { "Gold -$($symMap.EmotionalAwarenessCost), remove 1 card" }
                'ZenWeaver.ArachnidAcupuncture' { "Gold -$($symMap.ArachnidAcupunctureCost), remove 2 cards" }
                default { if ($efs.Count -gt 0) { $efs -join ", " } else { "See option description" } }
            }
            if ($efText -match '(?:[+-]|\b)0\b|base\.|DynamicVars|_\w+\[') {
                throw "Unresolved guide effect $($td.Name).$cb = $efText"
            }
            $shortOpt = $shortOpt -replace '^HOLD_ON_0$', 'HOLD_ON'
            if ($shortOpt -match '_') { $shortOpt = $shortOpt.Replace('_', ' ') }
            elseif (!$optKey) { $shortOpt = Clean-Name $shortOpt }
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
