# Fast static verification of hooks and sts2.dll invariants (no game launch required).
# Invoked automatically by scripts/verify-hooks.sh on Linux/macOS/Windows when pwsh and
# ICSharpCode.Decompiler.dll are present.
[CmdletBinding()]
param(
    [string]$DllPath
)

$ErrorActionPreference = "Stop"

$scriptDir = $PSScriptRoot
$root = Split-Path -Parent $scriptDir

function Join-Segments([string]$Base, [string[]]$Segments) {
    $p = $Base
    foreach ($s in $Segments) { $p = Join-Path $p $s }
    return $p
}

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
    throw "ICSharpCode.Decompiler.dll not found under ~/.nuget/packages/icsharpcode.decompiler (run dotnet restore on any project first)."
}

Add-Type -Path $decompilerDll.FullName
$dec = [ICSharpCode.Decompiler.CSharp.CSharpDecompiler]::new($DllPath, [ICSharpCode.Decompiler.DecompilerSettings]::new())
$ts = $dec.TypeSystem
$pe = [ICSharpCode.Decompiler.Metadata.PEFile]::new($DllPath)
$md = $pe.Metadata

$fail = 0

# --- 1. Hook existence check against CHECKS in scripts/verify-hooks.sh ---
$verifyShPath = Join-Path $scriptDir "verify-hooks.sh"
$verifyShText = [IO.File]::ReadAllText($verifyShPath)
if ($verifyShText -notmatch '(?ms)CHECKS="\s*(.*?)\s*"') {
    throw "Could not parse CHECKS block from $verifyShPath"
}
$checkLines = $Matches[1] -split "`r?`n" | Where-Object { $_.Trim() -ne "" }

$verifyPairs = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$verifyShortPairs = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

function Test-MemberExists([ICSharpCode.Decompiler.TypeSystem.ITypeDefinition]$td, [string]$memberName) {
    $visited = [System.Collections.Generic.HashSet[string]]::new()
    $queue = [System.Collections.Generic.Queue[ICSharpCode.Decompiler.TypeSystem.IType]]::new()
    $queue.Enqueue($td)
    while ($queue.Count -gt 0) {
        $cur = $queue.Dequeue()
        $curDef = $cur.GetDefinition()
        if ($null -eq $curDef -or -not $visited.Add($curDef.FullName)) { continue }
        foreach ($m in $curDef.Methods) { if ($m.Name -eq $memberName) { return $true } }
        foreach ($f in $curDef.Fields) { if ($f.Name -eq $memberName) { return $true } }
        foreach ($p in $curDef.Properties) { if ($p.Name -eq $memberName) { return $true } }
        foreach ($e in $curDef.Events) { if ($e.Name -eq $memberName) { return $true } }
        foreach ($bt in $curDef.DirectBaseTypes) { $queue.Enqueue($bt) }
    }
    return $false
}

Write-Host "=== 1. Hook existence ($($checkLines.Count) entries) ==="
foreach ($line in $checkLines) {
    $parts = $line.Trim().Split("|", 2)
    $fullType = $parts[0].Trim()
    $member = $parts[1].Trim()
    [void]$verifyPairs.Add("$fullType|$member")
    $shortType = $fullType.Split(".")[-1]
    [void]$verifyShortPairs.Add("$shortType|$member")

    $td = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new($fullType))
    if ($null -eq $td) {
        Write-Host ("FAIL  {0,-42} {1,-28} | type not found" -f $shortType, $member)
        $fail = 1
        continue
    }
    if (-not (Test-MemberExists $td $member)) {
        Write-Host ("FAIL  {0,-42} {1,-28} | member NOT FOUND" -f $shortType, $member)
        $fail = 1
    }
}
if ($fail -eq 0) {
    Write-Host "PASS  All $($checkLines.Count) hook members exist in sts2.dll"
}

# --- 2. HookCatalog <-> Mod source <-> verify-hooks.sh synchronization ---
Write-Host "=== 2. HookCatalog & verify-hooks.sh sync ==="
foreach ($modId in @("flatmap", "deckview", "playfast", "trainmode")) {
    $modDir = Join-Path $root $modId
    $rtPath = Join-Path (Join-Path $modDir "Runtime") "ModRuntime.cs"
    $rtText = [IO.File]::ReadAllText($rtPath)

    $catalog = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($m in [regex]::Matches($rtText, '\b(?:Method|Field|Property|PropertyGetter|PropertySetter)\(typeof\(([^)]+)\),\s*"([^"]+)"')) {
        [void]$catalog.Add("$($m.Groups[1].Value.Trim())|$($m.Groups[2].Value.Trim())")
    }

    $csFiles = Get-ChildItem -Path $modDir -Filter "*.cs" -Recurse |
        Where-Object { $_.FullName -notmatch '[/\\](bin|obj)[/\\]' -and $_.Name -ne "ModRuntime.cs" }

    foreach ($file in $csFiles) {
        $txt = [IO.File]::ReadAllText($file.FullName)
        foreach ($m in [regex]::Matches($txt, '\[HarmonyPatch\(typeof\(([^)]+)\),\s*"([^"]+)"')) {
            $pair = "$($m.Groups[1].Value.Trim())|$($m.Groups[2].Value.Trim())"
            if (-not $catalog.Contains($pair)) {
                Write-Host "FAIL  [$modId] $($file.Name): HarmonyPatch($pair) missing from HookCatalog"
                $fail = 1
            }
            if (-not $verifyShortPairs.Contains($pair)) {
                Write-Host "FAIL  [$modId] $($file.Name): HarmonyPatch($pair) missing from verify-hooks.sh"
                $fail = 1
            }
        }
        foreach ($m in [regex]::Matches($txt, 'Reflect\.(?:Field|Method|PropertyGetter|PropertySetter)\(typeof\(([^)]+)\),\s*"([^"]+)"')) {
            $pair = "$($m.Groups[1].Value.Trim())|$($m.Groups[2].Value.Trim())"
            if (-not $catalog.Contains($pair)) {
                Write-Host "FAIL  [$modId] $($file.Name): Reflect($pair) missing from HookCatalog"
                $fail = 1
            }
            if (-not $verifyShortPairs.Contains($pair)) {
                Write-Host "FAIL  [$modId] $($file.Name): Reflect($pair) missing from verify-hooks.sh"
                $fail = 1
            }
        }
    }
}
if ($fail -eq 0) {
    Write-Host "PASS  HookCatalog and verify-hooks.sh are 100% synchronized"
}

# --- 3. Map Transform2D.Inverse() consumer invariant ---
Write-Host "=== 3. Map Transform2D.Inverse() consumer invariant ==="
$inverseToks = [System.Collections.Generic.HashSet[int]]::new()
foreach ($h in $md.MemberReferences) {
    $mr = $md.GetMemberReference($h)
    if ($md.GetString($mr.Name) -eq "Inverse" -and $mr.Parent.Kind -eq [System.Reflection.Metadata.HandleKind]::TypeReference) {
        $tr = $md.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$mr.Parent)
        $parentFull = "$($md.GetString($tr.Namespace)).$($md.GetString($tr.Name))"
        if ($parentFull -eq "Godot.Transform2D") {
            $tok = [System.Reflection.Metadata.Ecma335.MetadataTokens]::GetToken([System.Reflection.Metadata.EntityHandle]$h)
            [void]$inverseToks.Add($tok)
        }
    }
}

$expectedMapInverse = @{
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.GetNetPositionFromScreenPosition" = 1
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.ProcessMouseEvent" = 1
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseModeMapDrawingInput._Input" = 1
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseModeMapDrawingInput.ProcessMouseDrawingEvent" = 1
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseHeldMapDrawingInput._Ready" = 1
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseHeldMapDrawingInput._Input" = 1
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NControllerMapDrawingInput._Process" = 2
}
$foundMapInverse = @{}
$unexpectedInverse = [System.Collections.Generic.List[string]]::new()

function CountTokenCalls([byte[]]$il, [System.Collections.Generic.HashSet[int]]$toks) {
    $count = 0
    for ($i = 0; $i -lt $il.Length - 4; $i++) {
        if ($il[$i] -eq 0x28 -or $il[$i] -eq 0x6F) {
            $tok = [BitConverter]::ToInt32($il, $i + 1)
            if ($toks.Contains($tok)) { $count++ }
        }
    }
    return $count
}

foreach ($th in $md.TypeDefinitions) {
    $td = $md.GetTypeDefinition($th)
    $ns = $md.GetString($td.Namespace)
    if ($ns -ne "MegaCrit.Sts2.Core.Nodes.Screens.Map" -and $ns -notlike "MegaCrit.Sts2.Core.Nodes.Cards*") {
        continue
    }
    $tName = "$ns.$($md.GetString($td.Name))"
    foreach ($mh in $td.GetMethods()) {
        $m = $md.GetMethodDefinition($mh)
        if ($m.RelativeVirtualAddress -eq 0) { continue }
        $il = $pe.GetMethodBody($m.RelativeVirtualAddress).GetILBytes()
        $hits = CountTokenCalls $il $inverseToks
        if ($hits -gt 0) {
            $key = "$tName.$($md.GetString($m.Name))"
            if ($expectedMapInverse.ContainsKey($key)) {
                $foundMapInverse[$key] = ($foundMapInverse[$key] ?? 0) + $hits
            } else {
                [void]$unexpectedInverse.Add("$key ($hits call(s))")
            }
        }
    }
}

foreach ($u in $unexpectedInverse) {
    Write-Host "FAIL  Unhandled Transform2D.Inverse() caller: $u"
    $fail = 1
}
foreach ($kv in $expectedMapInverse.GetEnumerator()) {
    $actual = $foundMapInverse[$kv.Key] ?? 0
    if ($actual -ne $kv.Value) {
        Write-Host "FAIL  $($kv.Key): expected $($kv.Value) Transform2D.Inverse() call(s), found $actual"
        $fail = 1
    }
}
if ($unexpectedInverse.Count -eq 0 -and $fail -eq 0) {
    Write-Host "PASS  All 8 Map Transform2D.Inverse() calls match FlatMap's patched set (0 unhandled in Map/Cards)"
}

# --- 4. NGridCardHolder override invariant ---
Write-Host "=== 4. NGridCardHolder override invariant ==="
$gridHolderTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder"))
if ($null -eq $gridHolderTd) {
    Write-Host "FAIL  NGridCardHolder not found"
    $fail = 1
} else {
    $badSmall = $gridHolderTd.Properties | Where-Object { $_.Name -eq "SmallScale" }
    $badUnfocus = $gridHolderTd.Methods | Where-Object { $_.Name -eq "OnUnfocus" }
    if ($badSmall) { Write-Host "FAIL  NGridCardHolder overrides SmallScale"; $fail = 1 }
    if ($badUnfocus) { Write-Host "FAIL  NGridCardHolder overrides OnUnfocus"; $fail = 1 }
    if (-not $badSmall -and -not $badUnfocus) {
        Write-Host "PASS  NGridCardHolder inherits SmallScale and OnUnfocus from NCardHolder"
    }
}

# --- 5. PlayFast WaitRules IL call-count invariant ---
Write-Host "=== 5. PlayFast WaitRules async IL call-count invariant ==="
$cmdWaitToks = [System.Collections.Generic.HashSet[int]]::new()
$cmdCustomToks = [System.Collections.Generic.HashSet[int]]::new()
$cmdTypeTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Commands.Cmd"))
if ($null -eq $cmdTypeTd) {
    Write-Host "FAIL  Cmd type not found"
    $fail = 1
} else {
    foreach ($cm in $cmdTypeTd.Methods) {
        $tok = [System.Reflection.Metadata.Ecma335.MetadataTokens]::GetToken($cm.MetadataToken)
        if ($cm.Name -eq "CustomScaledWait") { [void]$cmdCustomToks.Add($tok) }
        elseif ($cm.Name -eq "Wait" -and ($cm.Parameters.Count -eq 2 -or $cm.Parameters.Count -eq 3)) { [void]$cmdWaitToks.Add($tok) }
    }
}

$waitRulesText = [IO.File]::ReadAllText((Join-Segments $root @("playfast", "Patches", "WaitRules.cs")))
$rulePattern = '(?ms)new WaitRule\(typeof\(([^)]+)\),\s*"([^"]+)",\s*([^,]+),\s*expectedCustomCount:\s*(\d+),\s*expectedWaitCount:\s*(\d+),\s*customReplacement:\s*([^,]+),\s*wait2Replacement:\s*([^,]+),\s*wait3Replacement:\s*([^)]+)\)'
$ruleMatches = [regex]::Matches($waitRulesText, $rulePattern)
$typesByShort = @{}
foreach ($td in $ts.MainModule.TypeDefinitions) {
    $sn = $td.Name
    if (-not $typesByShort.ContainsKey($sn)) { $typesByShort[$sn] = @() }
    $typesByShort[$sn] += $td
}

$checkedRules = 0
foreach ($rm in $ruleMatches) {
    $shortType = $rm.Groups[1].Value.Trim()
    $methodName = $rm.Groups[2].Value.Trim()
    $paramSpec = $rm.Groups[3].Value.Trim()
    $expCustom = [int]$rm.Groups[4].Value
    $expWait = [int]$rm.Groups[5].Value
    $hasCustomRepl = $rm.Groups[6].Value.Trim() -ne "null"
    $hasWaitRepl = ($rm.Groups[7].Value.Trim() -ne "null") -or ($rm.Groups[8].Value.Trim() -ne "null")

    $cands = @($typesByShort[$shortType] | Where-Object { $_.Namespace -like "MegaCrit.Sts2.*" })
    if ($cands.Count -ne 1) {
        Write-Host "FAIL  WaitRule $($shortType).$($methodName): found $($cands.Count) candidate types"
        $fail = 1; continue
    }
    $targetTd = $cands[0]
    $paramCount = -1
    $paramTypeNames = @()
    if ($paramSpec -eq "Type.EmptyTypes") {
        $paramCount = 0
    } elseif ($paramSpec -match 'new\[\]\s*\{') {
        $paramTypeMatches = [regex]::Matches($paramSpec, 'typeof\(([^)]+)\)')
        $paramCount = $paramTypeMatches.Count
        foreach ($pt in $paramTypeMatches) {
            $raw = $pt.Groups[1].Value.Trim().Split('<')[0]
            if ($raw -eq "decimal") { $raw = "Decimal" }
            elseif ($raw -eq "bool") { $raw = "Boolean" }
            elseif ($raw -eq "float") { $raw = "Single" }
            elseif ($raw -eq "int") { $raw = "Int32" }
            $paramTypeNames += $raw.Split('.')[-1]
        }
    }

    $matchingMethods = @($targetTd.Methods | Where-Object {
        if ($_.Name -ne $methodName -or $_.TypeParameters.Count -ne 0) { return $false }
        if ($paramCount -lt 0) { return $true }
        if ($_.Parameters.Count -ne $paramCount) { return $false }
        for ($pi = 0; $pi -lt $paramCount; $pi++) {
            if ($_.Parameters[$pi].Type.Name -ne $paramTypeNames[$pi]) { return $false }
        }
        return $true
    })
    if ($matchingMethods.Count -ne 1) {
        Write-Host "FAIL  WaitRule $($shortType).$($methodName): matched $($matchingMethods.Count) overloads"
        $fail = 1; continue
    }
    $asyncAttr = $matchingMethods[0].GetAttributes() | Where-Object { $_.AttributeType.Name -eq "AsyncStateMachineAttribute" } | Select-Object -First 1
    if (-not $asyncAttr) {
        Write-Host "FAIL  WaitRule $($shortType).$($methodName): missing [AsyncStateMachine]"
        $fail = 1; continue
    }
    $smType = $asyncAttr.FixedArguments[0].Value
    $smDef = $smType.GetDefinition()
    $moveNext = $smDef.Methods | Where-Object { $_.Name -eq "MoveNext" } | Select-Object -First 1
    if (-not $moveNext) {
        Write-Host "FAIL  WaitRule $($shortType).$($methodName): MoveNext not found"
        $fail = 1; continue
    }
    $mnDef = $md.GetMethodDefinition([System.Reflection.Metadata.MethodDefinitionHandle]$moveNext.MetadataToken)
    $mnIl = $pe.GetMethodBody($mnDef.RelativeVirtualAddress).GetILBytes()
    $actualCustom = CountTokenCalls $mnIl $cmdCustomToks
    $actualWait = CountTokenCalls $mnIl $cmdWaitToks

    if ($hasCustomRepl -and $actualCustom -ne $expCustom) {
        Write-Host "FAIL  WaitRule $($shortType).$($methodName): CustomScaledWait count=$actualCustom (expected $expCustom)"
        $fail = 1
    }
    if ($hasWaitRepl -and $actualWait -ne $expWait) {
        Write-Host "FAIL  WaitRule $($shortType).$($methodName): Wait count=$actualWait (expected $expWait)"
        $fail = 1
    }
    $checkedRules++
}
if ($fail -eq 0) {
    Write-Host "PASS  All $checkedRules PlayFast WaitRules match exact MoveNext IL wait counts"
}

# --- 6. PlayFast CardPreview wait bridge invariant ---
Write-Host "=== 6. PlayFast preview wait bridge invariant ==="
$cardPileCode = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Commands.CardPileCmd"))
$cardCmdCode = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Commands.CardCmd"))
if ($cardPileCode -notmatch 'AddToCombatAndPreview[\s\S]*?Cmd\.Wait\(1f\)') {
    Write-Host "FAIL  CardPileCmd.AddToCombatAndPreview no longer calls Cmd.Wait(1f)"
    $fail = 1
} elseif ($cardCmdCode -notmatch 'AfflictAndPreview[\s\S]*?Cmd\.Wait\(1\.25f\)') {
    Write-Host "FAIL  CardCmd.AfflictAndPreview no longer calls Cmd.Wait(1.25f)"
    $fail = 1
} else {
    Write-Host "PASS  Preview bridge wait targets (1f and 1.25f) intact"
}

# --- 7. Training Mode RNG/Queue & GeneratedGuideData invariants ---
Write-Host "=== 7. Training Mode RNG/queue & guide invariants ==="
$runRngTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Entities.Rngs.RunRngType"))
$playerRngTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Entities.Rngs.PlayerRngType"))
$roomSetTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Rooms.RoomSet"))
$grabBagTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Runs.RelicGrabBag"))

$runRngCount = if ($runRngTd) { @($runRngTd.Fields | Where-Object { $_.IsConst }).Count } else { -1 }
$playerRngCount = if ($playerRngTd) { @($playerRngTd.Fields | Where-Object { $_.IsConst }).Count } else { -1 }
$roomSetFieldCount = if ($roomSetTd) { @($roomSetTd.Fields | Where-Object { -not $_.IsStatic }).Count } else { -1 }
$grabBagFieldCount = if ($grabBagTd) { @($grabBagTd.Fields | Where-Object { -not $_.IsStatic }).Count } else { -1 }

if ($runRngCount -ne 12) {
    Write-Host "FAIL  RunRngType has $runRngCount values (expected 12 — audit SandboxSanitizer)"
    $fail = 1
}
if ($playerRngCount -ne 4) {
    Write-Host "FAIL  PlayerRngType has $playerRngCount values (expected 4 — audit SandboxSanitizer)"
    $fail = 1
}
if ($roomSetFieldCount -ne 10) {
    Write-Host "FAIL  RoomSet has $roomSetFieldCount instance fields (expected 10 — audit SandboxSanitizer & PublicPoolReader)"
    $fail = 1
}
if ($grabBagFieldCount -ne 4) {
    Write-Host "FAIL  RelicGrabBag has $grabBagFieldCount instance fields (expected 4 — audit SandboxSanitizer)"
    $fail = 1
}

$genGuidePath = Join-Segments $root @("trainmode", "Data", "GeneratedGuideData.cs")
if (-not (Test-Path $genGuidePath)) {
    Write-Host "FAIL  Missing $genGuidePath (run scripts/generate-guides.ps1)"
    $fail = 1
} else {
    $genGuideText = [IO.File]::ReadAllText($genGuidePath)
    $dllMonsters = @($ts.MainModule.TypeDefinitions |
        Where-Object { $_.Namespace -eq "MegaCrit.Sts2.Core.Models.Monsters" -and -not $_.IsAbstract -and -not $_.DeclaringType } |
        Select-Object -ExpandProperty Name)
    $dllEvents = @($ts.MainModule.TypeDefinitions |
        Where-Object { $_.Namespace -eq "MegaCrit.Sts2.Core.Models.Events" -and -not $_.IsAbstract -and -not $_.DeclaringType } |
        Select-Object -ExpandProperty Name)

    $missingMonsters = @($dllMonsters | Where-Object { $genGuideText -notmatch [regex]::Escape("[`"$_`"] = new MonsterStaticGuide(") })
    $missingEvents = @($dllEvents | Where-Object { $genGuideText -notmatch [regex]::Escape("[`"$_`"] = new EventStaticGuide(") })

    if ($missingMonsters.Count -gt 0) {
        Write-Host "FAIL  GeneratedGuideData.cs missing MonsterModel coverage: $($missingMonsters -join ', ')"
        $fail = 1
    }
    if ($missingEvents.Count -gt 0) {
        Write-Host "FAIL  GeneratedGuideData.cs missing EventModel coverage: $($missingEvents -join ', ')"
        $fail = 1
    }
    if ($fail -eq 0) {
        Write-Host "PASS  RunRngType=$runRngCount, PlayerRngType=$playerRngCount, RoomSet=$roomSetFieldCount, RelicGrabBag=$grabBagFieldCount; guides cover $($dllMonsters.Count) monsters & $($dllEvents.Count) events"
    }
}

# --- 8. Mod interface hygiene & forward-compatibility guard ---
Write-Host "=== 8. Mod interface hygiene & forward-compatibility guard ==="
$tmFiles = Get-ChildItem -Path (Join-Path $root "trainmode") -Filter "*.cs" -Recurse |
    Where-Object { $_.FullName -notmatch '[/\\](bin|obj)[/\\]' }

$forbiddenPatterns = @(
    @{ Name = "Superseded RunManager reflection"; Pattern = 'typeof\(RunManager\)[^;\n]*("<State>k__BackingField"|"InitializeShared"|"InitializeRunLobby")' },
    @{ Name = "Superseded NMapPoint._runState reflection"; Pattern = 'typeof\(NMapPoint\)[^;\n]*"_runState"' },
    @{ Name = "Superseded NEventRoom._event reflection"; Pattern = 'typeof\(NEventRoom\)[^;\n]*"_event"' },
    @{ Name = "Hardcoded CombatManager internals"; Pattern = 'typeof\(CombatManager\)[^;\n]*("_turnState"|"_turnLoopTask"|"<StateTracker>k__BackingField"|"<History>k__BackingField"|"_cardOrPotionEffectDepth"|"_playerActionsDisabled"|"<IsPaused>k__BackingField"|"CombatSetUp"|"CombatBegan"|"CombatEnded"|"CombatWon"|"CreaturesChanged"|"TurnStarted"|"TurnEnded"|"PlayerEndedTurn"|"PlayerUnendedTurn"|"AboutToSwitchToEnemyTurn"|"PlayerActionsDisabledChanged")' },
    @{ Name = "Unsafe EventModel.InitialDescription access (crashes on ownerless Act 2/3 Ancients)"; Pattern = '\.InitialDescription\b' }
)

foreach ($file in $tmFiles) {
    $txt = [IO.File]::ReadAllText($file.FullName)
    foreach ($rule in $forbiddenPatterns) {
        if ($txt -match $rule.Pattern) {
            Write-Host "FAIL  [trainmode] $($file.Name): $($rule.Name) (use public STS2 lifecycle/API instead)"
            $fail = 1
        }
    }
    if ($file.FullName -match '[/\\](Staging|WhatIf)[/\\]' -and $txt -match 'new\s+CanvasLayer\b') {
        Write-Host "FAIL  [trainmode] $($file.Name): constructs CanvasLayer in Staging/WhatIf (implement IOverlayScreen and push to NOverlayStack)"
        $fail = 1
    }
}

$hookCounts = @()
foreach ($modId in @("flatmap", "deckview", "playfast", "trainmode")) {
    $rtPath = Join-Path (Join-Path (Join-Path $root $modId) "Runtime") "ModRuntime.cs"
    $rtText = [IO.File]::ReadAllText($rtPath)
    $cnt = ([regex]::Matches($rtText, '\b(?:Method|Field|Property|PropertyGetter|PropertySetter)\(typeof\(')).Count
    $hookCounts += "${modId}=$cnt"
}
if ($fail -eq 0) {
    Write-Host "PASS  Interface hygiene clean (no superseded reflection or overlay CanvasLayers); hooks per mod: $($hookCounts -join ', ')"
}

# --- 9. NTransition Continue/Shader-FadeOut contract invariant ---
Write-Host "=== 9. NTransition Continue/Shader-FadeOut contract invariant ==="
$transSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.NTransition"))
if ($transSrc -notmatch 'new StringName\("threshold"\)' -or
    $transSrc -notmatch 'FadeOut[\s\S]*?MouseFilter\s*=\s*MouseFilterEnum\.Stop' -or
    $transSrc -notmatch 'FadeIn[\s\S]*?GetShaderParameter\(_threshold\)[\s\S]*?return;' -or
    $transSrc -notmatch 'RoomFadeIn[\s\S]*?SetShaderParameter\(_threshold,\s*0f\)') {
    Write-Host "FAIL  NTransition shader/MouseFilter state machine changed in sts2.dll — audit StagingController.RunStagingGateAsync"
    $fail = 1
} else {
    $stagingPath = Join-Segments $root @("trainmode", "Staging", "StagingController.cs")
    $stagingText = [IO.File]::ReadAllText($stagingPath)
    $ancientType = $ts.MainModule.TypeDefinitions | Where-Object { $_.FullName -eq "MegaCrit.Sts2.Core.Models.AncientEventModel" } | Select-Object -First 1
    $archType = $ts.MainModule.TypeDefinitions | Where-Object { $_.FullName -eq "MegaCrit.Sts2.Core.Models.Events.TheArchitect" } | Select-Object -First 1
    if ($stagingText -notmatch 'GetShaderParameter\("threshold"\)' -or $stagingText -notmatch 'if\s*\(\s*wasFadedOut\s*&&\s*!\s*wasShaderFadeOut\s*\)\s*[\r\n\s]*await\s+rm\.FadeOut\(\)\s*;') {
        Write-Host "FAIL  StagingController.cs must skip rm.FadeOut() when entered via NTransition shader FadeOut (Continue/New Run)"
        $fail = 1
    } elseif (-not $ancientType -or -not $archType -or $stagingText -notmatch 'CanonicalEvent\s+is\s+AncientEventModel\s+or\s+TheArchitect') {
        Write-Host "FAIL  StagingController.cs must skip AncientEventModel and TheArchitect (and verify both types exist in sts2.dll)"
        $fail = 1
    } else {
        Write-Host "PASS  NTransition contract verified; StagingController guards shader-faded exit & skips AncientEventModel/TheArchitect"
    }
}

# --- 10. Sandbox Main Menu abort & NCard VFX pool-rescue invariants ---
Write-Host "=== 10. Sandbox Main Menu abort & NCard VFX pool-rescue invariants ==="
$ngameSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.NGame"))
$guardsPath = Join-Segments $root @("trainmode", "Sandbox", "SandboxGuards.cs")
$swapperPath = Join-Segments $root @("trainmode", "Sandbox", "RunContextSwapper.cs")
$stagingPath10 = Join-Segments $root @("trainmode", "Staging", "StagingController.cs")
$guardsText = [IO.File]::ReadAllText($guardsPath)
$swapperText = [IO.File]::ReadAllText($swapperPath)
$stagingText10 = [IO.File]::ReadAllText($stagingPath10)

$menuOk = $true
if ($ngameSrc -notmatch 'GoToTimeline\(\)[\s\S]*?RunManager\.Instance\.CleanUp\(\)' -or
    $ngameSrc -notmatch 'ReturnToMainMenu\(\)[\s\S]*?RunManager\.Instance\.CleanUp\(\)') {
    Write-Host "FAIL  NGame.ReturnToMainMenu / GoToTimeline cleanup flow changed in sts2.dll — audit SandboxGuards"
    $fail = 1
    $menuOk = $false
}
if ($guardsText -notmatch '\[HarmonyPatch\(typeof\(NGame\),\s*"ReturnToMainMenu"\)\][\s\S]*?AbortForMainMenu\(\)' -or
    $guardsText -notmatch '\[HarmonyPatch\(typeof\(NGame\),\s*"GoToTimeline"\)\][\s\S]*?AbortForMainMenu\(\)') {
    Write-Host "FAIL  SandboxGuards.cs must intercept both NGame.ReturnToMainMenu and NGame.GoToTimeline via AbortForMainMenu()"
    $fail = 1
    $menuOk = $false
}
if ($stagingText10 -notmatch 'TreeExiting\s*\+=[\s\S]*?proceedTcs\.TrySetCanceled\(\)') {
    Write-Host "FAIL  StagingController.cs must cancel proceedTcs when NStagingScreen exits the tree"
    $fail = 1
    $menuOk = $false
}
if ($swapperText -notmatch 'GodotObject\.IsInstanceValid\(saved\.RealNRun\)[\s\S]*?ActiveScreenUpdatedField\.SetValue') {
    Write-Host "FAIL  RunContextSwapper.cs must gate ActiveScreenUpdatedField restore on GodotObject.IsInstanceValid(saved.RealNRun)"
    $fail = 1
    $menuOk = $false
}
if ($menuOk) {
    Write-Host "PASS  Sandbox Main Menu / Timeline abort & ActiveScreenContext validity guards verified"
}

$vfxOk = $true
$knownVfxTypes = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($kn in @(
    "MegaCrit.Sts2.Core.Nodes.Vfx.NCardEnchantVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.NCardFlyPowerVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.NCardFlyVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.NCardSmithVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustQuickVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardRemoveVfx",
    "MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardTransformShineVfx"
)) {
    [void]$knownVfxTypes.Add($kn)
}

$unexpectedCardVfx = [System.Collections.Generic.List[string]]::new()
foreach ($t in $ts.MainModule.TypeDefinitions) {
    if ($null -ne $t.DeclaringType -or $t.Namespace -notlike "MegaCrit.Sts2.Core.Nodes.Vfx*") { continue }
    $hasCardField = $false
    foreach ($f in $t.Fields) {
        if ($f.Type.Name -eq "NCard") { $hasCardField = $true; break }
    }
    if ($hasCardField -and -not $knownVfxTypes.Contains($t.FullName)) {
        $vfxSrc = $dec.DecompileTypeAsString($t.FullTypeName)
        if ($vfxSrc -match '(_card|CardNode)\w*\??\.QueueFreeSafely') {
            $unexpectedCardVfx.Add($t.FullName)
        }
    }
}
if ($unexpectedCardVfx.Count -gt 0) {
    Write-Host "FAIL  New Vfx type(s) call QueueFreeSafely on an NCard field — audit RunContextSwapper.NeutralizeCardVfxBeforeRescue: $($unexpectedCardVfx -join ', ')"
    $fail = 1
    $vfxOk = $false
}

$exhaustVfxSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustVfx"))
$quickVfxSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustQuickVfx"))
$powerVfxSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.Vfx.NCardFlyPowerVfx"))
if ($exhaustVfxSrc -notmatch '_cardNode\.QueueFreeSafely\(\)' -or
    $quickVfxSrc -notmatch 'CardVfxContainer\.AddChildSafely' -or
    $quickVfxSrc -notmatch '_cardNode\.QueueFreeSafely\(\)' -or
    $powerVfxSrc -notmatch 'CardNode\.QueueFreeSafely\(\)') {
    Write-Host "FAIL  Audited NCard VFX lifecycle changed in sts2.dll — review RunContextSwapper.NeutralizeCardVfxBeforeRescue"
    $fail = 1
    $vfxOk = $false
}

if ($swapperText -match 'GetParent\(\)\s+is\s+NCardExhaustQuickVfx') {
    Write-Host "FAIL  RunContextSwapper.cs still contains inverted GetParent() is NCardExhaustQuickVfx check"
    $fail = 1
    $vfxOk = $false
}
if ($swapperText -notmatch 'NeutralizeCardVfxBeforeRescue' -or
    $swapperText -notmatch 'NCardExhaustVfx' -or
    $swapperText -notmatch 'NCardExhaustQuickVfx' -or
    $swapperText -notmatch 'NCardFlyPowerVfx' -or
    $swapperText -notmatch 'NCardTransformShineVfx') {
    Write-Host "FAIL  RunContextSwapper.cs must neutralize NCardExhaustVfx, NCardExhaustQuickVfx, NCardFlyPowerVfx, and NCardTransformShineVfx before pool rescue"
    $fail = 1
    $vfxOk = $false
}
if ($vfxOk) {
    Write-Host "PASS  NCard VFX pool-rescue safety invariants verified across sts2.dll & RunContextSwapper.cs"
}

# --- 11. Monster behavior hover graph, condensed layouts, and Refight / invalid-run safety invariants ---
$refightOk = $true
$nCreatureTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Nodes.Combat.NCreature"))
foreach ($reqMember in @("OnFocus", "OnUnfocus", "OnTargetingStarted", "Hitbox", "Entity")) {
    if (-not (Test-MemberExists $nCreatureTd $reqMember)) {
        Write-Host "FAIL  NCreature.$reqMember missing in sts2.dll (needed by CombatMonsterHoverHost)"
        $fail = 1
        $refightOk = $false
    }
}
$monsterModelTd = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new("MegaCrit.Sts2.Core.Models.MonsterModel"))
foreach ($reqMember in @("MoveStateMachine", "NextMove")) {
    if (-not (Test-MemberExists $monsterModelTd $reqMember)) {
        Write-Host "FAIL  MonsterModel.$reqMember missing in sts2.dll (needed by CombatMonsterHoverHost)"
        $fail = 1
        $refightOk = $false
    }
}

$stagingUiText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Staging/NStagingScreen.cs"))
if ($stagingUiText -match 'BuildMoveTable|BuildCombatWikiContent') {
    Write-Host "FAIL  NStagingScreen.cs should delegate monster move behavior to hover graph instead of inline BuildMoveTable/BuildCombatWikiContent"
    $fail = 1
    $refightOk = $false
}
if ($stagingUiText -notmatch 'ActionButtonRole\.SafeTest' -or $stagingUiText -notmatch 'ActionButtonRole\.RealCommit') {
    Write-Host "FAIL  NStagingScreen.cs must use universal ActionButtonRole.SafeTest and ActionButtonRole.RealCommit"
    $fail = 1
    $refightOk = $false
}
$whatIfUiText = [IO.File]::ReadAllText((Join-Path $root "trainmode/WhatIf/NWhatIfPanel.cs"))
if ($whatIfUiText -notmatch 'TrainModeWhatIfTargetSelect' -or $whatIfUiText -notmatch 'ActionButtonRole\.SafeTest') {
    Write-Host "FAIL  NWhatIfPanel.cs must expose condensed TrainModeWhatIfTargetSelect OptionButton and ActionButtonRole.SafeTest"
    $fail = 1
    $refightOk = $false
}

$tmConfigText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Config/TrainModeConfig.cs"))
if ($tmConfigText -notmatch '_allowAcceptRefightResult\s*=\s*false') {
    Write-Host "FAIL  TrainModeConfig._allowAcceptRefightResult must default to false (opt-in rule override only)"
    $fail = 1
    $refightOk = $false
}

$guardsText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Sandbox/SandboxGuards.cs"))
foreach ($guardTarget in @(
    'UpdateProgressAfterCombatWon',
    'UpdateProgressWithRunData',
    'CheckForDefeatedAllEnemiesAchievement',
    'AfterBossDefeated',
    'AfterRunEnded',
    'CreateRunHistoryEntry',
    'UploadRunMetrics',
    'IncrementArchitectDamage'
)) {
    if ($guardsText -notmatch [Regex]::Escape("`"$guardTarget`"")) {
        Write-Host "FAIL  SandboxGuards.cs missing invalid-run guard for $guardTarget"
        $fail = 1
        $refightOk = $false
    }
}

$runMgrOnEndedSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Runs.RunManager"))
foreach ($sinkCall in @("UpdateProgressWithRunData", "AfterRunEnded", "CreateRunHistoryEntry", "UploadRunMetrics", "DeleteCurrentRun", "IncrementArchitectDamage")) {
    if ($runMgrOnEndedSrc -notmatch [Regex]::Escape($sinkCall)) {
        Write-Host "FAIL  RunManager progress sink $sinkCall changed or moved in sts2.dll — audit SandboxGuards"
        $fail = 1
        $refightOk = $false
    }
}

$refightCtrlText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Refight/RefightController.cs"))
if ($refightCtrlText -notmatch 'IsAbandoned' -or $refightCtrlText -notmatch 'AllowAcceptRefightResult') {
    Write-Host "FAIL  RefightController.cs must guard defeat interception behind !rm.IsAbandoned and TrainModeConfig.AllowAcceptRefightResult"
    $fail = 1
    $refightOk = $false
}

foreach ($modDir in @("flatmap", "deckview", "playfast", "trainmode")) {
    $modPath = Join-Path $root $modDir
    if (-not (Test-Path $modPath)) { continue }
    $csFiles = Get-ChildItem -Path $modPath -Filter "*.cs" -Recurse |
        Where-Object { $_.FullName -notmatch '[/\\](bin|obj)[/\\]' }
    foreach ($f in $csFiles) {
        $srcText = [IO.File]::ReadAllText($f.FullName)
        if ($srcText -match 'override\s+(?:public|protected)\s+void\s+_Draw\s*\(') {
            Write-Host "FAIL  $($f.FullName) declares override void _Draw() — Godot 4 skips non-source-generated _Draw in mod DLLs; connect CanvasItem.SignalName.Draw instead"
            $fail = 1
            $refightOk = $false
        }
    }
}

$graphUiText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Guides/NMonsterBehaviorGraph.cs"))
if ($graphUiText -notmatch 'CanvasItem\.SignalName\.Draw') {
    Write-Host "FAIL  NMonsterBehaviorGraph.cs must wire EdgeCanvas with CanvasItem.SignalName.Draw"
    $fail = 1
    $refightOk = $false
}
if ($graphUiText -match 'CallDeferred\s*\(\s*MethodName\.RepositionAfterLayout\s*\)') {
    Write-Host "FAIL  NMonsterBehaviorGraph.cs must use Callable.From(RepositionAfterLayout).CallDeferred() rather than source-generated MethodName"
    $fail = 1
    $refightOk = $false
}

if ($refightOk) {
    Write-Host "PASS  Combat hover graph, condensed layouts, and Refight invalid-run invariants verified"
}

Write-Host ""
if ($fail -eq 0) {
    Write-Host "ALL HOOKS & INVARIANTS PASSED"
    exit 0
} else {
    Write-Host "HOOKS OR INVARIANTS FAILED — fix before shipping"
    exit 1
}
