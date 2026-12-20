# Fast static verification of hooks and sts2.dll invariants (no game launch required).
# Invoked automatically by scripts/verify-hooks.sh on Linux/macOS/Windows when pwsh and
# ICSharpCode.Decompiler.dll are present.
[CmdletBinding()]
param(
    [string]$DllPath,
    [switch]$UpdateFingerprints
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

# --- 6b. PlayFast combat-entry HP bar, HUD, and room-fade tween invariants ---
Write-Host "=== 6b. PlayFast combat-entry HP bar & room-fade tween invariants ==="
$pfEntryOk = $true
$stateDisplayCode = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.Combat.NCreatureStateDisplay"))
if ($stateDisplayCode -notmatch '(?s)public void AnimateIn\(HealthBarAnimMode mode\).*?HealthBarAnimMode\.SpawnedAtCombatStart.*?_showHideTween = CreateTween\(\).*?modulate:a.*?\.SetDelay\(') {
    Write-Host "FAIL  NCreatureStateDisplay.AnimateIn no longer uses _showHideTween with SpawnedAtCombatStart delay"
    $fail = 1; $pfEntryOk = $false
}
if ($stateDisplayCode -notmatch '(?s)public Tween AnimateInSimple\(\).*?_showHideTween = CreateTween\(\).*?\.SetDelay\(0\.5\).*?return _showHideTween;') {
    Write-Host "FAIL  NCreatureStateDisplay.AnimateInSimple no longer returns delayed _showHideTween"
    $fail = 1; $pfEntryOk = $false
}
if ($stateDisplayCode -notmatch '(?s)public Tween\? AnimateOutSimple\(\).*?_showHideTween = CreateTween\(\).*?\.SetDelay\(0\.5\).*?return _showHideTween;') {
    Write-Host "FAIL  NCreatureStateDisplay.AnimateOutSimple no longer returns delayed _showHideTween"
    $fail = 1; $pfEntryOk = $false
}
$transitionCode = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.NTransition"))
if ($transitionCode -notmatch '(?s)public async Task RoomFadeOut\(\).*?await _tween\.AwaitFinished\(this\)' -or
    $transitionCode -notmatch '(?s)public async Task RoomFadeIn\(bool showTransition = true\).*?await _tween\.AwaitFinished\(this\)') {
    Write-Host "FAIL  NTransition.RoomFadeOut/RoomFadeIn no longer await _tween.AwaitFinished(this)"
    $fail = 1; $pfEntryOk = $false
}
foreach ($hudSpec in @(
    @{ Type = "MegaCrit.Sts2.Core.Nodes.Combat.NEnergyCounter";  Pattern = '(?s)public void AnimIn\(\).*?_animInTween = CreateTween\(\)' },
    @{ Type = "MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile"; Pattern = '(?s)public virtual void AnimIn\(\).*?_positionTween = CreateTween\(\)' },
    @{ Type = "MegaCrit.Sts2.Core.Nodes.Combat.NEndTurnButton";  Pattern = '(?s)private void AnimIn\(\).*?_positionTween = CreateTween\(\)' },
    @{ Type = "MegaCrit.Sts2.Core.Nodes.Combat.NPower";          Pattern = '(?s)public override void _Ready\(\).*?_animInTween = CreateTween\(\)' }
)) {
    $hudCode = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new($hudSpec.Type))
    if ($hudCode -notmatch $hudSpec.Pattern) {
        Write-Host "FAIL  $($hudSpec.Type) combat-entry tween field/method drifted"
        $fail = 1; $pfEntryOk = $false
    }
}
if ($pfEntryOk) {
    Write-Host "PASS  PlayFast combat-entry HP bar, HUD, and NTransition room-fade tween invariants intact"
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
if ($swapperText -notmatch 'GodotObject\.IsInstanceValid\(saved\.HostScene\)[\s\S]*?ActiveScreenUpdatedField\.SetValue') {
    Write-Host "FAIL  RunContextSwapper.cs must gate ActiveScreenUpdatedField restore on GodotObject.IsInstanceValid(saved.HostScene)"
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
$timerSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Nodes.TopBar.NRunTimer"))
if ($timerSrc -notmatch 'CallDeferred\("DeferredInit"\)' -or $swapperText -notmatch 'timer\.Free\(\)') {
    Write-Host "FAIL  Audit deferred startup of the practice timer on same-frame rollback"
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
$runnerText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Sandbox/DetachedSandboxRunner.cs"))
$whatIfUiText = [IO.File]::ReadAllText((Join-Path $root "trainmode/WhatIf/NWhatIfPanel.cs"))
$pickerText = [IO.File]::ReadAllText((Join-Path $root "trainmode/WhatIf/NTargetPickerControl.cs"))
$choiceText = [IO.File]::ReadAllText((Join-Path $root "trainmode/WhatIf/NCardRewardChoiceStrip.cs"))
$portraitText = [IO.File]::ReadAllText((Join-Path $root "trainmode/UI/MonsterPortraitHelper.cs"))
$adjustText = [IO.File]::ReadAllText((Join-Path $root "trainmode/WhatIf/NStateAdjustmentStrip.cs"))
$historyText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Sandbox/HistoricalRunStateBuilder.cs"))
if ($pickerText -notmatch 'TrainModeWhatIfTargetSelect' -or $pickerText -notmatch 'view.Intersects' -or
    $pickerText -notmatch 'frame\.IsVisibleInTree\(\)' -or
    $portraitText -notmatch 'Resized, Callable\.From\(TryPopulate\), \(uint\)GodotObject\.ConnectFlags\.Deferred' -or
    $swapperText -notmatch '(?s)HostScene\.Visible = false;.*?Profile\.Mount\(\)' -or
    $swapperText -notmatch '(?s)DetachAndRescuePoolables\(sandbox\).*?sandbox\.Free\(\).*?saved\.RunManagerFields.*?saved\.Profile\.Restore\(\).*?saved\.HostScene\.Visible = saved\.RealVisible' -or
    $whatIfUiText -notmatch 'ActionButtonRole\.SafeTest' -or
    $runnerText -notmatch '(?s)EnterSandboxAsync\(saved, prep\).*?SandboxSanitizer.PrepareRoom\(prep, scenario\).*?SpecialFightSession.Activate' -or
    $whatIfUiText -notmatch '(?s)_modal.RemoveChild\(this\).*?_modal.Clear\(\).*?RunAsync\(scenario\).*?_modal.Add\(this\)' -or
    $choiceText -notmatch '(?s)CardModel.FromSerializable\(.*?NCard.Create\(preview\).*?preview.Owner = owner.*?NGridCardHolder.Create\(card\)' -or
    $choiceText -notmatch 'holder.QueueFreeSafely\(\)' -or $choiceText -match 'card.QueueFree' -or
    $portraitText -notmatch 'slot.Transform = new Transform2D' -or $portraitText -match 'Rng.Chaotic' -or
    $adjustText -notmatch 'PotionFactory.GetPotionOptions' -or $adjustText -notmatch 'HypotheticalMutationKind.ProcurePotion' -or
    $historyText -match 'Player.CreateForNewRun\(' -or $historyText -notmatch 'SaveManager.FromJson<RunHistory>' -or
    $swapperText -notmatch '(?s)LoadRunAssets\(.*?LoadActAssets\(.*?NRun.Create\(') {
    Write-Host "FAIL  Review simulator modal, preview pool ownership, portrait fitting, potions and detached history"
    $fail = 1
    $refightOk = $false
}

# Modal precedence, native ownership, saved inventory, and cache lifecycle relied on by Training Mode.
$simulatorContracts = @{
    "Nodes.Screens.ScreenContext.ActiveScreenContext" = @('(?s)OpenModal.*?MainMenu.*?submenuStack.Peek\(\).*?NMapScreen.Instance.IsOpen.*?NOverlayStack.Instance.Peek\(')
    "Nodes.Screens.Map.NMapScreen" = @(
        '(?s)void Close\(bool animateOut.*?IsOpen = false.*?ActiveScreenContext.Instance.Update',
        '(?s)NMapScreen Open\(bool isOpenedFromTopBar.*?IsOpen = true.*?_targetDragPos =.*?ActiveScreenContext.Instance.Update',
        '(?s)void _Notification\(int what\).*?RunManager.Instance.MapSelectionSynchronizer.PlayerVoteChanged -=',
        '(?s)void OnVisibilityChanged\(\).*?RunManager.Instance.InputSynchronizer.StartOverridingCursorPositioning',
        'NAncientMapPoint.Create\(map.StartingMapPoint, this, act.Ancient, _runState\)')
    "Nodes.Screens.MainMenu.NSubmenu" = @('(?s)void OnScreenVisibilityChange\(\).*?base.Visible.*?OnSubmenuShown\(\)')
    "Models.ActModel" = @('_rooms.Ancient = rng.NextItem\(GetUnlockedAncients\(unlockState\)')
    "Nodes.CommonUi.NModalContainer" = @('(?s)OpenModal = \(IScreenContext\)modalToCreate.*?AddBlockingScreen', '(?s)void Clear\(\).*?GetChildren\(\).*?QueueFreeSafely\(\).*?OpenModal = null.*?RemoveBlockingScreen', 'void ClearIfOpen\(Node node\)')
    "Nodes.Screens.RunHistoryScreen.NRunHistory" = @('(?s)RefreshAndSelectRun\(int index\).*?DisplayRun\(readSaveResult.SaveData\).*?_outOfDateVisual.Visible = true', '_history = history;', '_selectedPlayerIcon = playerIcon;', 'playerIcon.Player.Character')
    "Nodes.Screens.GameOverScreen.NGameOverScreen" = @('IOverlayScreen', '(?s)void AfterOverlayShown\(\).*?base.Visible = true', '(?s)void AfterOverlayHidden\(\).*?base.Visible = false')
    "Nodes.NRun" = @('NOverlayStack.Instance.Push\(NGameOverScreen.Create', 'NGame.Instance\?.CurrentRunNode')
    "Nodes.NGame" = @('MainMenu => RootSceneContainer.CurrentScene as NMainMenu', 'CurrentRunNode => RootSceneContainer.CurrentScene as NRun')
    "Nodes.Combat.NCreatureVisuals" = @('Bounds = GetNode<Control>\("%Bounds"\)', 'base.Scale = Vector2.One \* scale')
    "Helpers.GodotTreeExtensions" = @('(?s)QueueFreeSafely\(this Node node\).*?RemoveChildSafely\(node\).*?NodePool.Free\(poolable\)')
    "Helpers.AscensionHelper" = @('RunManager.Instance.HasAscension\(level\)', 'RunManager.Instance.IsDread\(\)')
    "Nodes.Audio.NRunMusicController" = @('(?s)void StopMusic\(\).*?_proxy.Call\(_stopAmbience\).*?_currentTrack = null', '(?s)void UpdateMusic\(\).*?UpdateAmbience\(\)', '_currentAmbience != ambientSfx')
    "Nodes.Screens.MainMenu.NMainMenu" = @('PlayMusic\("event:/music/menu_update"\)')
    "Nodes.Cards.NCard" = @('NodePool.Get<NCard>\(\)', 'LocalContext.IsMine\(_model\)', 'MarkCardAsSeen\(_model\)')
    "Nodes.Cards.Holders.NGridCardHolder" = @('(?s)override void _ExitTree\(\).*?IsAncestorOf\(base.CardNode\).*?CardNode\?.QueueFreeSafely\(\).*?CardNode = null')
    "Nodes.Screens.CardSelection.NCardRewardSelectionScreen" = @('(?s)NCard.Create\(.*?NGridCardHolder.Create\(.*?UpdateVisuals\(PileType.None, CardPreviewMode.Normal\).*?holder.Scale = holder.SmallScale')
    "Runs.RunHistoryUtilities" = @('Deck = player.Deck', 'Relics = player.Relics', 'Potions = player.Potions', 'MaxPotionSlotCount = player.MaxPotionSlotCount', 'Modifiers = run.Modifiers', 'MapPointHistory = run.MapPointHistory')
    "Entities.Players.Player" = @('IsActiveForHooks = Creature.IsAlive', 'save.Deck.Select\(CardModel.FromSerializable\)', 'save.Relics.Select\(RelicModel.FromSerializable\)', 'LoadPotions\(save.Potions\)')
    "Multiplayer.NetSingleplayerGameService" = @('defaultNetId = 1;', 'NetId => 1uL')
    "Models.PotionPoolModel" = @('GetUnlockedPotions\(UnlockState unlockState\)')
    "Factories.PotionFactory" = @('Character.PotionPool.GetUnlockedPotions.*?ModelDb.PotionPool<SharedPotionPool>\(\).GetUnlockedPotions')
    "Commands.PotionCmd" = @('(?s)Hook.ShouldProcurePotion\(.*?AddPotionInternal\(.*?Hook.AfterPotionProcured')
    "Assets.PreloadManager" = @('LoadRunAssets\(IEnumerable<CharacterModel>', 'LoadActAssets\(ActModel act\)', 'LoadCommonAndMainMenuAssets\(\)', 'Cache.UnloadAssets')
}
foreach ($entry in $simulatorContracts.GetEnumerator()) {
    $src = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.$($entry.Key)"))
    foreach ($pattern in $entry.Value) {
        if ($src -cnotmatch $pattern) {
            Write-Host "FAIL  Simulator contract changed in $($entry.Key): $pattern"
            $fail = 1
            $refightOk = $false
        }
    }
}

$tmConfigText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Config/TrainModeConfig.cs"))
$sanitizerText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Sandbox/SandboxSanitizer.cs"))
if ($sanitizerText -notmatch '(?s)save\.SerializableRng = new RunRngSet.*save\.Players\[0\]\.Rng = new PlayerRngSet.*RunState\.FromSerializable\(save\)' -or
    $sanitizerText -notmatch 'new SavedActMap' -or $sanitizerText -notmatch 'new BlitzActMap' -or
    $sanitizerText -match '\.Map\s*=\s*realState\.Map' -or $sanitizerText -notmatch 'DailyTime\.HasValue') {
    Write-Host "FAIL  Rebind RNG streams before restoring odds and rebuild the private map for eligible runs"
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
$saveManagerSrc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Saves.SaveManager"))
$profileSrc = [IO.File]::ReadAllText((Join-Path $root "trainmode/Sandbox/SandboxProfile.cs"))
if ($saveManagerSrc -notmatch 'return _mockInstance;' -or
    $runMgrOnEndedSrc -notmatch '(?s)SetUpSavedSingleplayer\(.*?shouldSave: true' -or
    $profileSrc -notmatch 'new MockGodotFileIo' -or
    $swapperText -notmatch 'SetShouldSave\.Invoke\(rm, new object\[\] \{ false \}\)' -or
    $guardsText -notmatch 'BlockPersistence => IsInSandbox \|\| SandboxProfile\.IsDetachedCall;' -or
    $guardsText -notmatch 'NAbandonRunConfirmPopup') {
    Write-Host "FAIL  Audit the private practice profile, save gate, modal guard and delayed callbacks"
    $fail = 1
    $refightOk = $false
}
foreach ($sinkCall in @("UpdateProgressWithRunData", "AfterRunEnded", "CreateRunHistoryEntry", "UploadRunMetrics", "DeleteCurrentRun", "IncrementArchitectDamage")) {
    if ($runMgrOnEndedSrc -notmatch [Regex]::Escape($sinkCall)) {
        Write-Host "FAIL  RunManager progress sink $sinkCall changed or moved in sts2.dll — audit SandboxGuards"
        $fail = 1
        $refightOk = $false
    }
}

$refightCtrlText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Refight/RefightController.cs"))
$refightUiText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Refight/NRefightOverlay.cs"))
if (($tmConfigText + $guardsText + $refightCtrlText + $refightUiText) -match 'AllowAcceptRefightResult|DefeatIntercept|RefightSaveMerger|CapturePostCombatSave|AcceptRefightAndContinue' -or
    $refightCtrlText -match 'SaveManager\.Instance\.|\.OnEnded\(' -or
    $refightCtrlText -notmatch 'TrialComparison\.ForState' -or $refightCtrlText -notmatch 'ReferenceEquals\(_activeSnapshot\.Owner') {
    Write-Host "FAIL  Refights must be practice-only and belong to the current fight and starting state"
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

# Special fights (HP multipliers & multi-elite sandbox encounters) invariants
$specialPatchText = [IO.File]::ReadAllText((Join-Path $root "trainmode/Sandbox/SpecialFightPatches.cs"))
if ($pickerText -notmatch 'TrainModeWhatIfEnemyHpSelect' -or
    $stagingUiText -notmatch 'TrainModeStagingEnemyHpSelect' -or
    $stagingUiText -notmatch 'TrainModeStagingOtherFightsBtn' -or
    $refightUiText -notmatch 'TrainModeRefightEnemyHpSelect' -or
    $runnerText -notmatch '(?s)SpecialFightSession\.Clear\(\).*?RunContextSwapper\.Restore\(saved\)' -or
    $specialPatchText -notmatch 'Hook_BeforeCombatStart' -or
    $specialPatchText -notmatch 'SetUniqueMonsterHpValue' -or
    $specialPatchText -notmatch 'ReferenceEquals\(__instance, SpecialFightSession\.ScaledCombat\)' -or
    $specialPatchText -notmatch 'EncounterModel_Slots' -or
    $specialPatchText -notmatch 'NCombatRoom_AdjustCreatureScaleForAspectRatio' -or
    $specialPatchText -notmatch 'ReferenceEquals\(combat, \(combat.RunState.CurrentRoom as CombatRoom\)' -or
    $swapperText -notmatch 'RestorePart\(Guides.CombatMonsterHoverHost.HideAll\)' -or
    $specialPatchText -notmatch '(?s)SceneContainer\.Scale =.*?SceneContainer\.Position =.*?UpdateCreatureNavigation\(' -or
    $specialPatchText -notmatch 'node\.GlobalPosition = marker\.GlobalPosition' -or
    $specialPatchText -notmatch 'DoFadeOutOnAllSegments' -or
    $specialPatchText -notmatch 'CanonicalInstance\.HasScene') {
    Write-Host "FAIL  Special-fight UI selectors, teardown SpecialFightSession.Clear(), or HP/multi-elite patches missing"
    $fail = 1
    $refightOk = $false
}
# The initial roll uses unscaled peer HP, then AfterAddedToRoom normalizes it.
# Only later creations and new phase pools should be scaled individually.
$specialContracts = [ordered]@{
    "Combat.CombatManager" = @('(?s)await AfterCreatureAdded\(creature, turnState.State\).*?await Hook.BeforeCombatStart\(', 'state.SortEnemiesBySlotName\(')
    "Combat.CombatState" = @('(?s)Enemies => _enemies;.*?creaturesOnSide = .*?_enemies\);.*?creature.SetUniqueMonsterHpValue\(creaturesOnSide,.*?AttachCreature\(creature\)', 'Encounter\.Slots\.IndexOf')
    "Entities.Creatures.Creature" = @('(?s)SetUniqueMonsterHpValue\(.*?from e in creaturesOnSide.*?select e.MaxHp\)', '(?s)ScaleMonsterHpForMultiplayer\(.*?if \(playerCount != 1\)')
    "Models.Monsters.PhantasmalGardener" = @('Creature.SlotName == "first"', 'Creature.SlotName == "fourth"')
    "Models.Monsters.DecimillipedeSegment" = @('ScaleHpForMultiplayer\(MaxInitialHp', 'PowerCmd.Apply<ReattachPower>')
    "Models.Powers.ReattachPower" = @('CreatureCmd.Heal\(base.Owner, base.Amount\)', 'where c.HasPower<ReattachPower>')
    "Models.Monsters.TestSubject" = @('ScaleHpForMultiplayer\(baseRespawnHp', 'SecondFormHp', 'ThirdFormHp')
    "Models.Monsters.ToughEgg" = @('ScaleHpForMultiplayer\(base.RunRng.Niche')
    "Models.Monsters.WaterfallGiant" = @('SetMaxAndCurrentHp\(base.Creature, 999999999m\)', 'InfiniteWithoutNumbers')
    "Models.Powers.InfestedPower" = @('PhrogParasiteElite.GetWrigglerSlotName', 'TriggerEliteSecondPhase\(')
    "Models.ActModel" = @('SecondBossEncounter => _rooms.SecondBoss', 'AllEliteEncounters =>')
    "Models.EncounterModel" = @('(?s)if \(HasScene\).*?Add\(ScenePath\).*?UnionWith\(ExtraAssetPaths\).*?MonstersWithSlots.*?UnionWith\(item.AssetPaths\)')
    "Nodes.Combat.NCreatureVisuals" = @('Bounds = GetNode<Control>\("%Bounds"\)')
    "Nodes.Combat.NCreature" = @('Hitbox.Size = size;', 'Hitbox.GlobalPosition = base.GlobalPosition')
    "Nodes.Rooms.NCombatRoom" = @(
        '(?s)CreateEnemyNodes\(\);.*?SceneContainer.Scale = .*?SceneContainer.Position \+= .*?AdjustCreatureScaleForAspectRatio\(\);',
        '(?s)_enemyContainer.AddChildSafely\(EncounterSlots\).*?EncounterSlots.Position -= new Vector2\(1920f, 1080f\) \* 0.5f',
        'nCreature.GlobalPosition = EncounterSlots.GetNode<Marker2D>\(creature.SlotName\).GlobalPosition',
        'orderby n.GlobalPosition.X', '_enemyContainer.Position = SceneContainer.Size \* 0.5f')
}
foreach ($entry in $specialContracts.GetEnumerator()) {
    $src = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.$($entry.Key)"))
    foreach ($pattern in $entry.Value) {
        if ($src -cnotmatch $pattern) {
            Write-Host "FAIL  Special fight contract changed in $($entry.Key): $pattern"
            $fail = 1
            $refightOk = $false
        }
    }
}

# The synthetic host must inherit the base scene and slot getters. The other
# component may supply a native slot template, including future summon markers.
$actScenes = @{ Overgrowth = 'PhrogParasiteElite'; Underdocks = 'PhantasmalGardenersElite'; Hive = 'DecimillipedeElite'; Glory = 'KnightsElite' }
foreach ($actName in $actScenes.Keys) {
    $src = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Models.Acts.$actName"))
    $encounterNames = @([regex]::Matches($src, 'ModelDb\.Encounter<(\w+)>') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    $counts = @{ Elite = 0; Boss = 0 }
    foreach ($encName in $encounterNames) {
        $enc = $dec.DecompileTypeAsString([ICSharpCode.Decompiler.TypeSystem.FullTypeName]::new("MegaCrit.Sts2.Core.Models.Encounters.$encName"))
        if ($enc -notmatch 'RoomType => RoomType\.(Elite|Boss);') { continue }
        $kind = $Matches[1]
        $counts[$kind]++
        if ($kind -ne 'Elite') { continue }
        $hasTemplate = $encName -eq $actScenes[$actName]
        if (($hasTemplate -ne ($enc -match 'override bool HasScene => true')) -or
            (!$hasTemplate -and $enc -match 'override [^\n]* (Slots|HasScene)\b') -or
            $enc -match 'override [^\n]* (OnCreatureSpawned|OnCombatSetup|CreateBackground|GetBackgroundAssets|CreateScene|ScenePath|HasCustomBackground|CustomMusic)\b') {
            Write-Host "FAIL  $actName/$encName composition requires review of slots, setup, assets and background"
            $fail = 1
            $refightOk = $false
        }
    }
    if ($counts.Elite -ne 3 -or $counts.Boss -ne 3 -or $actScenes[$actName] -notin $encounterNames) {
        Write-Host "FAIL  $actName encounter pool changed ($($counts.Elite) elites, $($counts.Boss) bosses)"
        $fail = 1
        $refightOk = $false
    }
}
foreach ($encTd in ($ts.MainModule.TypeDefinitions | Where-Object { $_.Namespace -eq "MegaCrit.Sts2.Core.Models.Encounters" })) {
    $hasSceneProp = $encTd.Properties | Where-Object { $_.Name -eq "HasScene" -and $_.Getter -ne $null }
    if ($hasSceneProp) {
        $propSrc = $dec.DecompileAsString([System.Reflection.Metadata.EntityHandle]$hasSceneProp.Getter.MetadataToken)
        if ($propSrc -match 'return\s+false\s*;') {
            Write-Host "FAIL  $($encTd.Name) overrides HasScene => false; base EncounterModel.HasScene postfix would be bypassed"
            $fail = 1
            $refightOk = $false
        }
    }
}

if ($refightOk) {
    Write-Host "PASS  Combat hover graph, condensed layouts, and Refight invalid-run invariants verified"
    Write-Host "PASS  Special fight HP, slots, scene transforms, teardown and act pools (12 elites, 12 bosses)"
}

# --- 12. Compiled DLL reflection audit across all 5 mods (HookCatalog, CompiledReferences, Harmony bindings) ---
Write-Host "=== 12. Compiled DLL reflection audit across all 5 mods ==="
$modSpecs = @(
    @{ Id = "flatmap";   Dll = Join-Segments $root @("flatmap", "bin", "flatmap.dll");     Ns = "FlatMap" }
    @{ Id = "deckview";  Dll = Join-Segments $root @("deckview", "bin", "deckview.dll");   Ns = "DeckView" }
    @{ Id = "playfast";  Dll = Join-Segments $root @("playfast", "bin", "playfast.dll");   Ns = "PlayFast" }
    @{ Id = "trainmode"; Dll = Join-Segments $root @("trainmode", "bin", "trainmode.dll"); Ns = "TrainMode" }
    @{ Id = "bellbound"; Dll = Join-Segments $root @("bellbound", "bin", "bellbound.dll"); Ns = "Bellbound.Runtime" }
)

$missingBins = @($modSpecs | Where-Object { -not (Test-Path $_.Dll) })
if ($missingBins.Count -gt 0) {
    foreach ($mb in $missingBins) {
        Write-Host "FAIL  Missing compiled DLL '$($mb.Dll)' — run 'pwsh ./scripts/build.ps1' first"
    }
    $fail = 1
} else {
    $sts2Dir = Split-Path -Parent $DllPath
    $auditScript = Join-Path ([IO.Path]::GetTempPath()) ("sts2_audit_" + [Guid]::NewGuid().ToString("N") + ".ps1")
    $auditCode = @'
param([string]$Sts2Dir, [string]$RepoRoot)
$ErrorActionPreference = "Stop"

Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
public static class Sts2AuditResolver {
    public static void Install(string dir) {
        AssemblyLoadContext.Default.Resolving += (alc, name) => {
            string p = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(p) ? alc.LoadFromAssemblyPath(p) : null;
        };
    }
}
"@
[Sts2AuditResolver]::Install($Sts2Dir)

$null = [System.Reflection.Assembly]::LoadFrom((Join-Path $Sts2Dir "0Harmony.dll"))
$null = [System.Reflection.Assembly]::LoadFrom((Join-Path $Sts2Dir "sts2.dll"))
$null = [System.Reflection.Assembly]::LoadFrom((Join-Path $Sts2Dir "GodotSharp.dll"))

$mods = @(
    @{ Id="flatmap";   Dll=(Join-Path $RepoRoot "flatmap/bin/flatmap.dll");     Ns="FlatMap" }
    @{ Id="deckview";  Dll=(Join-Path $RepoRoot "deckview/bin/deckview.dll");   Ns="DeckView" }
    @{ Id="playfast";  Dll=(Join-Path $RepoRoot "playfast/bin/playfast.dll");   Ns="PlayFast" }
    @{ Id="trainmode"; Dll=(Join-Path $RepoRoot "trainmode/bin/trainmode.dll"); Ns="TrainMode" }
    @{ Id="bellbound"; Dll=(Join-Path $RepoRoot "bellbound/bin/bellbound.dll"); Ns="Bellbound.Runtime" }
)

$bfAll = [System.Reflection.BindingFlags]"Public,NonPublic,Instance,Static,DeclaredOnly"
$bfStatic = [System.Reflection.BindingFlags]"Public,NonPublic,Static"
$bfLookup = [System.Reflection.BindingFlags]"Public,NonPublic,Instance,Static,FlattenHierarchy"

$issues = 0
$totalPatches = 0

foreach ($m in $mods) {
    $asm = [System.Reflection.Assembly]::LoadFrom($m.Dll)

    $hc = $asm.GetType("$($m.Ns).HookCatalog")
    if ($null -eq $hc) {
        Write-Host "FAIL  [$($m.Id)] Missing $($m.Ns).HookCatalog"
        $issues++
    } else {
        $missing = $hc.GetMethod("FindMissing", $bfStatic).Invoke($null, @())
        foreach ($x in $missing) {
            Write-Host "FAIL  [$($m.Id)] HookCatalog.FindMissing: $x"
            $issues++
        }
    }

    $cr = $asm.GetType("$($m.Ns).CompiledReferences")
    if ($null -eq $cr) {
        Write-Host "FAIL  [$($m.Id)] Missing $($m.Ns).CompiledReferences"
        $issues++
    } else {
        $unres = $cr.GetMethod("FindUnresolved", $bfStatic).Invoke($null, @($asm))
        foreach ($x in $unres) {
            Write-Host "FAIL  [$($m.Id)] CompiledReferences.FindUnresolved: $x"
            $issues++
        }
    }

    foreach ($t in $asm.GetTypes()) {
        $attrs = @($t.GetCustomAttributes($false) | Where-Object { $_.GetType().Name -eq "HarmonyPatch" })
        if ($attrs.Count -eq 0) { continue }
        $totalPatches++

        $hm = [HarmonyLib.HarmonyMethodExtensions]::GetFromType($t)
        $merged = [HarmonyLib.HarmonyMethod]::Merge($hm)
        $targets = @()
        if ($null -ne $merged.declaringType -and $merged.methodName) {
            if ($merged.methodType -eq [HarmonyLib.MethodType]::Getter) {
                $targets = @([HarmonyLib.AccessTools]::PropertyGetter($merged.declaringType, $merged.methodName))
            } elseif ($merged.methodType -eq [HarmonyLib.MethodType]::Setter) {
                $targets = @([HarmonyLib.AccessTools]::PropertySetter($merged.declaringType, $merged.methodName))
            } elseif ($merged.methodType -eq [HarmonyLib.MethodType]::Constructor) {
                $targets = @([HarmonyLib.AccessTools]::Constructor($merged.declaringType, $merged.argumentTypes))
            } elseif ($null -ne $merged.argumentTypes) {
                $targets = @([HarmonyLib.AccessTools]::Method($merged.declaringType, $merged.methodName, $merged.argumentTypes))
            } else {
                $overloads = @($merged.declaringType.GetMethods($bfLookup) | Where-Object { $_.Name -eq $merged.methodName -and $_.DeclaringType -eq $merged.declaringType })
                if ($overloads.Count -gt 1) {
                    Write-Host "FAIL  [$($m.Id)] Ambiguous overload ($($overloads.Count)): $($t.Name) -> $($merged.declaringType.Name).$($merged.methodName) (specify Type[] arg types)"
                    $issues++
                }
                $targets = @([HarmonyLib.AccessTools]::Method($merged.declaringType, $merged.methodName))
            }
        } elseif ($null -ne $t.GetMethod("TargetMethod", $bfAll)) {
            $targets = @($t.GetMethod("TargetMethod", $bfAll).Invoke($null, @()))
        } elseif ($null -ne $t.GetMethod("TargetMethods", $bfAll)) {
            $targets = @($t.GetMethod("TargetMethods", $bfAll).Invoke($null, @()))
        }

        if ($targets.Count -eq 0 -or $null -eq $targets[0]) {
            Write-Host "FAIL  [$($m.Id)] Harmony target unresolved: $($t.Name)"
            $issues++
            continue
        }

        foreach ($orig in $targets) {
            $origParams = @($orig.GetParameters())
            $origParamMap = @{}
            foreach ($op in $origParams) { $origParamMap[$op.Name] = $op }
            $origRet = if ($orig -is [System.Reflection.MethodInfo]) { $orig.ReturnType } else { [void] }

            foreach ($pmName in @("Prefix", "Postfix", "Finalizer")) {
                $pm = $t.GetMethod($pmName, $bfAll)
                if ($null -eq $pm) { continue }
                foreach ($p in $pm.GetParameters()) {
                    $pn = $p.Name
                    $pt = if ($p.ParameterType.IsByRef) { $p.ParameterType.GetElementType() } else { $p.ParameterType }
                    if ($pn -eq "__instance") {
                        if ($orig.IsStatic -or -not $pt.IsAssignableFrom($orig.DeclaringType)) {
                            Write-Host "FAIL  [$($m.Id)] __instance mismatch in $($t.Name).$($pmName): $($pt.Name) vs $($orig.DeclaringType.Name)"
                            $issues++
                        }
                    } elseif ($pn -eq "__result") {
                        if ($origRet -eq [void] -or (-not $pt.IsAssignableFrom($origRet) -and -not $origRet.IsAssignableFrom($pt))) {
                            Write-Host "FAIL  [$($m.Id)] __result mismatch in $($t.Name).$($pmName): $($pt.Name) vs $($origRet.Name)"
                            $issues++
                        }
                    } elseif ($pn -in @("__state", "__originalMethod", "__exception", "__runOriginal", "__args")) {
                        # Standard Harmony injection parameter
                    } elseif ($pn.StartsWith("___")) {
                        $fname = $pn.Substring(3)
                        $fi = [HarmonyLib.AccessTools]::Field($orig.DeclaringType, $fname)
                        if ($null -eq $fi) {
                            Write-Host "FAIL  [$($m.Id)] ___field not found in $($t.Name).$($pmName): $($orig.DeclaringType.Name).$fname"
                            $issues++
                        } elseif (-not $pt.IsAssignableFrom($fi.FieldType) -and -not $fi.FieldType.IsAssignableFrom($pt)) {
                            Write-Host "FAIL  [$($m.Id)] ___field type mismatch in $($t.Name).$($pmName): $($pt.Name) vs $($fi.FieldType.Name)"
                            $issues++
                        }
                    } else {
                        if (-not $origParamMap.ContainsKey($pn)) {
                            Write-Host "FAIL  [$($m.Id)] Parameter '$pn' not found in $($t.Name).$($pmName) -> $($orig.DeclaringType.Name).$($orig.Name)"
                            $issues++
                        } else {
                            $opt = $origParamMap[$pn].ParameterType
                            if ($opt.IsByRef) { $opt = $opt.GetElementType() }
                            if (-not $pt.IsAssignableFrom($opt) -and -not $opt.IsAssignableFrom($pt)) {
                                Write-Host "FAIL  [$($m.Id)] Parameter '$pn' type mismatch in $($t.Name).$($pmName): $($pt.Name) vs $($opt.Name)"
                                $issues++
                            }
                        }
                    }
                }
            }
        }
    }
}

if ($issues -gt 0) {
    Write-Host "Reflection audit failed with $issues issue(s) across $totalPatches HarmonyPatch classes"
    exit 1
}
Write-Host "PASS  All 5 compiled DLLs passed HookCatalog, CompiledReferences, and Harmony binding audit ($totalPatches patch classes)"
exit 0
'@
    try {
        [IO.File]::WriteAllText($auditScript, $auditCode, [System.Text.UTF8Encoding]::new($false))
        & pwsh -NoProfile -File $auditScript -Sts2Dir $sts2Dir -RepoRoot $root
        if ($LASTEXITCODE -ne 0) { $fail = 1 }
    } finally {
        Remove-Item $auditScript -Force -ErrorAction SilentlyContinue
    }
}

# --- 13. Vanilla method-body drift guard for Prefix => false overrides ---
Write-Host "=== 13. Vanilla method-body drift guard (Prefix => false overrides) ==="
$fpPath = Join-Path $scriptDir "vanilla-override-fingerprints.json"
$overrideTargets = @(
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|PlayStartOfActAnimation",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|UpdateScrollPosition",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_Input",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|GetNetPositionFromScreenPosition",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|GetScreenPositionFromNetPosition",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapMarker|HideMapPoint",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|RefreshColorInstantly",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|_Process",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|RefreshColorInstantly",
    "MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder|OnFocus",
    "MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|OnUnfocus",
    "MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|DoCardHoverEffects",
    "MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|AnimShow",
    "MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|DisplayCards",
    "MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnObtainedSort",
    "MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnCardTypeSort",
    "MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnCostSort",
    "MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnAlphabetSort",
    "MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMainMenu|OpenTimelineFromGameOverScreen",
    "MegaCrit.Sts2.Core.Runs.RunManager|EnterRoomInternal",
    "MegaCrit.Sts2.Core.Runs.RunManager|OnEnded",
    "MegaCrit.Sts2.Core.Models.EncounterModel|CreateScene",
    "MegaCrit.Sts2.Core.Achievements.AchievementsHelper|AfterBossDefeated",
    "MegaCrit.Sts2.Core.Achievements.AchievementsHelper|AfterRunEnded",
    "MegaCrit.Sts2.Core.Achievements.AchievementsHelper|CheckForDefeatedAllEnemiesAchievement",
    "MegaCrit.Sts2.Core.Combat.CombatManager|LoseCombat",
    "MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController|UpdateMusicParameter",
    "MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController|TriggerEliteSecondPhase",
    "MegaCrit.Sts2.Core.Models.Powers.InfestedPower|RevealWrigglersAfterDeathAnim",
    "MegaCrit.Sts2.Core.Nodes.Combat.NCombatUi|OnCombatWon",
    "MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer|Add",
    "MegaCrit.Sts2.Core.Nodes.NGame|GoToTimeline",
    "MegaCrit.Sts2.Core.Nodes.NGame|ReturnToMainMenu",
    "MegaCrit.Sts2.Core.Nodes.NRun|ShowGameOverScreen",
    "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|Open",
    "MegaCrit.Sts2.Core.Platform.StatsManager|IncrementArchitectDamage",
    "MegaCrit.Sts2.Core.Rooms.CombatRoom|OfferRoomEndRewards",
    "MegaCrit.Sts2.Core.Runs.Metrics.MetricUtilities|UploadRunMetrics",
    "MegaCrit.Sts2.Core.Runs.RunHistoryUtilities|CreateRunHistoryEntry",
    "MegaCrit.Sts2.Core.Runs.RunManager|Abandon",
    "MegaCrit.Sts2.Core.Runs.RunManager|Proceed",
    "MegaCrit.Sts2.Core.Runs.RunManager|ProceedFromTerminalRewardsScreen",
    "MegaCrit.Sts2.Core.Runs.RunManager|ProceedFromTerminalRewardsScreenAsync",
    "MegaCrit.Sts2.Core.Runs.RunManager|WriteReplay",
    "MegaCrit.Sts2.Core.Saves.SaveManager|DeleteCurrentRun",
    "MegaCrit.Sts2.Core.Saves.SaveManager|IncrementNumReloads",
    "MegaCrit.Sts2.Core.Saves.SaveManager|SaveProgressFile",
    "MegaCrit.Sts2.Core.Saves.SaveManager|SaveRun",
    "MegaCrit.Sts2.Core.Saves.SaveManager|SaveRunHistory",
    "MegaCrit.Sts2.Core.Saves.SaveManager|UpdateProgressAfterCombatWon",
    "MegaCrit.Sts2.Core.Saves.SaveManager|UpdateProgressWithRunData",
    "MegaCrit.Sts2.Core.Models.Powers.ReattachPower|DoFadeOutOnAllSegments"
)

# Enforce coverage completeness for every bool Prefix override in all four main mods.
$shortTargets = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($ot in $overrideTargets) {
    $parts = $ot.Split("|", 2)
    $shortType = $parts[0].Split(".")[-1]
    [void]$shortTargets.Add("$shortType|$($parts[1])")
}
$uncoveredPrefixes = [System.Collections.Generic.List[string]]::new()
foreach ($modDir in @("flatmap", "deckview", "playfast", "trainmode")) {
    $csFiles = Get-ChildItem -Path (Join-Path $root $modDir) -Filter "*.cs" -Recurse |
        Where-Object { $_.FullName -notmatch '[/\\](bin|obj)[/\\]' }
    foreach ($f in $csFiles) {
        $srcText = [IO.File]::ReadAllText($f.FullName)
        $patchMatches = [regex]::Matches($srcText, '\[HarmonyPatch\(typeof\(([^)]+)\),\s*"([^"]+)"')
        for ($pi = 0; $pi -lt $patchMatches.Count; $pi++) {
            $pm = $patchMatches[$pi]
            $startIdx = $pm.Index
            $endIdx = if ($pi + 1 -lt $patchMatches.Count) { $patchMatches[$pi + 1].Index } else { $srcText.Length }
            $chunk = $srcText.Substring($startIdx, $endIdx - $startIdx)
            if ($chunk -match '\bstatic\s+bool\s+Prefix\s*\(') {
                $shortPair = "$($pm.Groups[1].Value.Trim())|$($pm.Groups[2].Value.Trim())"
                if (-not $shortTargets.Contains($shortPair)) {
                    $uncoveredPrefixes.Add("[$modDir] $($f.Name): $shortPair")
                }
            }
        }
    }
}
if ($uncoveredPrefixes.Count -gt 0) {
    foreach ($up in $uncoveredPrefixes) {
        Write-Host "FAIL  Prefix => false override missing from Section 13 fingerprint list: $up"
    }
    $fail = 1
}

$computedFingerprints = [ordered]@{}
foreach ($ot in ($overrideTargets | Sort-Object)) {
    $parts = $ot.Split("|", 2)
    $td = $ts.MainModule.GetTypeDefinition([ICSharpCode.Decompiler.TypeSystem.TopLevelTypeName]::new($parts[0]))
    if ($null -eq $td) {
        Write-Host "FAIL  Fingerprint target type not found: $($parts[0])"
        $fail = 1
        continue
    }
    $ms = @($td.Methods | Where-Object { $_.Name -eq $parts[1] })
    if ($ms.Count -eq 0) {
        Write-Host "FAIL  Fingerprint target method not found: $ot"
        $fail = 1
        continue
    }
    $decompiled = ($ms | ForEach-Object { $dec.DecompileAsString([System.Reflection.Metadata.EntityHandle]$_.MetadataToken) }) -join "`n"
    $norm = ($decompiled -replace "`r`n", "`n").Trim()
    $sha = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($norm))).ToLowerInvariant()
    $computedFingerprints[$ot] = $sha
}

if ($UpdateFingerprints) {
    $jsonText = ($computedFingerprints | ConvertTo-Json -Depth 3) + "`n"
    [IO.File]::WriteAllText($fpPath, $jsonText, [System.Text.UTF8Encoding]::new($false))
    Write-Host "PASS  Updated $($computedFingerprints.Count) vanilla override fingerprints in scripts/vanilla-override-fingerprints.json"
} elseif (-not (Test-Path $fpPath)) {
    Write-Host "FAIL  Missing $fpPath — run 'pwsh ./scripts/verify-invariants.ps1 -UpdateFingerprints' after auditing overrides"
    $fail = 1
} else {
    $expectedJson = [IO.File]::ReadAllText($fpPath) | ConvertFrom-Json
    $driftCount = 0
    foreach ($kv in $computedFingerprints.GetEnumerator()) {
        $prop = $expectedJson.PSObject.Properties[$kv.Key]
        if ($null -eq $prop) {
            Write-Host "FAIL  Missing entry '$($kv.Key)' in vanilla-override-fingerprints.json (run with -UpdateFingerprints after auditing)"
            $driftCount++
        } elseif ($prop.Value -ne $kv.Value) {
            Write-Host "FAIL  Vanilla method body changed for '$($kv.Key)' (Prefix => false override may skip a game update!) — decompile & audit, then run 'pwsh ./scripts/verify-invariants.ps1 -UpdateFingerprints'"
            $driftCount++
        }
    }
    if ($driftCount -gt 0) {
        $fail = 1
    } elseif ($uncoveredPrefixes.Count -eq 0) {
        Write-Host "PASS  All $($computedFingerprints.Count) Prefix => false override targets match recorded vanilla method bodies"
    }
}

# --- 14. Bellbound model, asset & localization invariants ---
Write-Host "=== 14. Bellbound model/asset/loc invariants ==="
$bellboundScript = Join-Segments $root @("bellbound", "tools", "verify_bellbound.ps1")
& pwsh -NoProfile -File $bellboundScript -DllPath $DllPath
if ($LASTEXITCODE -ne 0) {
    Write-Host "FAIL  verify_bellbound.ps1 failed"
    $fail = 1
}

Write-Host ""
if ($fail -eq 0) {
    Write-Host "ALL HOOKS & INVARIANTS PASSED"
    exit 0
} else {
    Write-Host "HOOKS OR INVARIANTS FAILED — fix before shipping"
    exit 1
}
