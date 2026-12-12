# FlatMap & DeckView — development environment

Everything here is about *inspecting the game* and *building the mod*. It is
deliberately explicit so nobody has to rediscover it. All scripts support both
native Linux (`pwsh` / bash / python) and Windows (PowerShell).

## Compatibility policy: preflight, then enable all-or-nothing

`Runtime/ModRuntime.cs` (per mod) validates every private/string-named game member before
Harmony applies a patch (`HookCatalog.FindMissing`). It also resolves every game member
the mod's own compiled IL references (`CompiledReferences.FindUnresolved`): a public
signature change otherwise passes the hook check and throws `MissingMethodException` the
first time the call runs. (STS2 v0.113.0 changed `NHotkeyManager.PushHotkeyReleasedBinding`
and `RemoveHotkeyReleasedBinding`; the v0.110.1 FlatMap build threw inside
`NCapstoneContainer.Open` and left the map stuck open.) Missing members produce one
explicit `DISABLED` log with the full list, and STS2 continues with its vanilla UI.
If `PatchAll` fails partway, the mod calls `UnpatchAll(HarmonyId)`; every callback
also checks `ModRuntime.Enabled`, so even an unsuccessful rollback cannot run a
half-enabled feature. This preflight revert-with-warning runs in **all** builds.

**Strict (dev) vs public — the failure mode differs, controlled by `PUBLIC_BUILD`:**
- **Dev/local build (default):** an unexpected error in *our own* patch/input/draw
  code **re-throws (crashes loudly)** — we never mask our own bugs. This is the
  "work or crash" rule for us.
- **Public release build (`-p:PublicBuild=true`, set by `scripts/package.ps1`;
  `build.ps1 -Public`):** those same boundaries **revert to vanilla with a warning**
  instead of crashing a player's game (we can't control their STS2 version).
- Functionally identical on a correct version + correct code; only the failure mode
  differs. Do in-game checks on a normal `build.ps1` build; `package.ps1` rebuilds the
  public variant into the archive.

Keep `HookCatalog` and `scripts/verify-hooks.sh` synchronized whenever a game
integration changes.

## The game

- Install root: `C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\`
  (from WSL: `/mnt/c/Program Files (x86)/Steam/steamapps/common/Slay the Spire 2/`).
- Managed DLLs live in `…\Slay the Spire 2\data_sts2_windows_x86_64\`.
  The mod references `sts2.dll`, `GodotSharp.dll`, `0Harmony.dll` from there
  (reference-only — nothing is bundled or copied).
- Current compatibility target: game version **v0.115.0**.

## Decompiler (how to read game internals)

We have **no bundled decompiled source** — decompile on demand from `sts2.dll`.

- Tool: **ilspycmd** (ICSharpCode.Decompiler CLI), installed as a *Windows*
  dotnet global tool at:
  `/mnt/c/Users/ernes/.dotnet/tools/ilspycmd.exe`  (version 8.2.0.7535)
- It is a Windows exe; invoke it directly from WSL with the full path.

```bash
ILSPY="/mnt/c/Users/ernes/.dotnet/tools/ilspycmd.exe"
DLL="C:\\Program Files (x86)\\Steam\\steamapps\\common\\Slay the Spire 2\\data_sts2_windows_x86_64\\sts2.dll"

# List every type (Class/Struct/Enum … with fully-qualified names):
"$ILSPY" -l c "$DLL"

# Decompile one (or several) fully-qualified types to C# on stdout:
"$ILSPY" -t "MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen" "$DLL"
"$ILSPY" -t "MegaCrit.Sts2.Core.Map.ActMap" -t "MegaCrit.Sts2.Core.Map.MapPoint" "$DLL"
```

Notes:
- `-t` on a big type can take a couple of minutes — allow up to ~5 min per call.
- `scripts/verify-hooks.sh` uses `ilspycmd` from `PATH`, then the maintainer default above.
  Set `ILSPY` and `STS2_DLL` to override either path.
- Reinstall if ever missing:
  `"/mnt/c/Program Files/dotnet/dotnet.exe" tool install --global ilspycmd --version 8.2.0.7535`
  (the bare `latest` package has a broken `DotnetToolSettings.xml`; pin the version).

## Building & verifying

- Building the mod references `sts2.dll`, `GodotSharp.dll`, and `0Harmony.dll`
  from the local Steam install (auto-detected on both Linux `data_sts2_linuxbsd_x86_64`
  and Windows `data_sts2_windows_x86_64`; override via `-p:Sts2Data=...` or `STS2_DATA`).
- Cross-platform PowerShell scripts (`pwsh` on Linux or `powershell`/`pwsh` on Windows):

```powershell
# Build all mods (<id>/bin/<id>.dll)
pwsh ./scripts/build.ps1

# Regenerate static monster/event guide table from sts2.dll (if STS2 updates)
pwsh ./scripts/generate-guides.ps1

# Build and install into <game>/mods/<id>/ for local testing
pwsh ./scripts/build.ps1 -Install

# Remove local <game>/mods/<id>/ copies so Steam Workshop builds load instead
pwsh ./scripts/build.ps1 -CleanLocal

# Package public release archives in dist/
pwsh ./scripts/package.ps1
```

- Fast static + `sts2.dll` IL invariant verification (`scripts/verify-hooks.sh` ->
  `scripts/verify-invariants.ps1` via `pwsh` + `ICSharpCode.Decompiler` or `ilspycmd`):
  verifies all 300+ string hooks, 100% `HookCatalog` sync across all 4 main mods, all `Transform2D.Inverse()` callers
  in `Screens.Map` / `Cards`, `NGridCardHolder` non-override invariants, exact PlayFast
  `WaitRules` IL call counts, Training Mode RNG/queue & `GeneratedGuideData.cs` invariants,
  compiled DLL Harmony binding + `CompiledReferences` reflection audits across all 5 mods (Section 12),
  `scripts/vanilla-override-fingerprints.json` drift detection for `Prefix => false` overrides (Section 13),
  and `bellbound/tools/verify_bellbound.ps1` (Section 14).
- Post-release live in-game verification (`python3 scripts/verify-live.py`, using dev-only
  `tests/liveverify/` and reusable `LiveVerifyContext`): launches STS2 cleanly (preserving `.cfg`
  and `current_run.save`), exercises live drawing accuracy (`< 2px`), Flat/Classic toggling,
  DeckView sizing/toggling/sorting, Settings injection, and Training Mode UI flows
  (`NStagingScreen` / `NWhatIfPanel` `IOverlayScreen` focus, scene-tree `CanvasLayer` occlusion
  checks via `AssertNotOccludedAt`, `RelicCmd`/`CardPileCmd` execution inside sandbox, map hover
  positioning, and normalized `SerializableRun` save invariance), then cleans up and checks
  `godot.log` for zero `DISABLED`, version-mismatch, or Workshop-shadowing errors. Pass
  `--screenshots <dir>` to capture UI screenshots during a run.
- Launch with `--nomods` for a vanilla A/B comparison. See `PUBLISHING.md` for releases.

## Source organization

The repo hosts **four fully independent mods** (separate DLLs, manifests, Harmony ids, configs,
hook preflights — no shared assembly):

**FlatMap (map), `flatmap/`:**
- `flatmap/FlatMapMod.cs` — `FlatMapController` and Harmony patches driving the real `NMapScreen`
  in place (layout application, Neon Rims on live `NMapPoint`s, left-side marker, share-button
  fallback, `F` mode flip).
- `flatmap/Map/FlatMapLayoutEngine.cs` — pure screen-space geometry, weighted floor spacing,
  two-boss support, reachability BFS, visited `?` resolution, and exact `Drawings` affine transform.
- `flatmap/Map/FlatMapOverlays.cs` — event-driven `FlatBackdrop`, `FlatPathsLayer`, and responsive
  `FlatChromeOverlay` (bottom-left switches + bottom-right act title).
- `flatmap/Runtime/ModRuntime.cs` — compatibility catalog, guarded Harmony lifecycle, reflection helpers.
- `flatmap/Config/FlatMapConfig.cs` — persisted user settings and debug opt-ins (`user://flatmap.cfg`;
  first run migrates the flat preference from the legacy `user://deckview.cfg`).
- `flatmap/UI/ToggleSwitch.cs` — game-native toggles with automatic light/dark background contrast.
- `layout/` — pure map layout algorithm (with two-boss spine alignment) and offline test executable.

**DeckView (deck zoom), `deckview/`:**
- `deckview/DeckViewMod.cs` — `NCardGrid` allowlist shrink patches, unified single-owner pointer
  hover (`GridHoverGate`), guarded `T` hotkey, scroll-locked reinit flush, and responsive on-screen
  "Mini-cards" toggles across deck view, card piles, card library, and card-select screens.
- `deckview/Runtime/ModRuntime.cs`, `deckview/Config/DeckViewConfig.cs`
  (`user://deckview.cfg`, the historical location), `deckview/UI/ToggleSwitch.cs`.

**Play Fast (pacing), `playfast/`:**
- `playfast/PlayFastMod.cs` — mod entry point and startup preflight.
- `playfast/Runtime/AsyncWaitPatcher.cs` — discovers async state machines via `[AsyncStateMachine]`,
  preflights exact `Cmd.Wait` / `Cmd.CustomScaledWait` call counts in `MoveNext()`, and swaps call
  operands 1-for-1 without stack manipulation.
- `playfast/Patches/WaitRules.cs`, `TweenPatches.cs`, `TransitionPatches.cs` — three toggleable
  pillars (Combat & End Turn, Game Over & Post-Run, Rooms/Rewards/Transitions).
- `playfast/Config/PlayFastConfig.cs` (`user://playfast.cfg`), `playfast/UI/PlayFastSettings.cs`
  (native Settings → General rows under vanilla `FastMode`).

**Training Mode (staging, sandbox & map predictor), `trainmode/`:**
- `trainmode/TrainModeMod.cs`, `trainmode/Runtime/ModRuntime.cs`, `trainmode/Config/TrainModeConfig.cs`
  (`user://trainmode.cfg`), `trainmode/UI/TrainModeSettings.cs`.
- `trainmode/Core/` — `AltSeedManager.cs`, `PublicDistributionMath.cs`, `PublicPoolReader.cs`.
- `trainmode/Data/GeneratedGuideData.cs` — static monster/event guide extraction generated by
  `scripts/generate-guides.ps1`, paired with runtime `trainmode/Guides/GuideResolver.cs`.
- `trainmode/Sandbox/` — `SandboxScenario.cs`, `SandboxSanitizer.cs`, `RunContextSwapper.cs`,
  `SandboxGuards.cs`, `SandboxProfile.cs`, `DetachedSandboxRunner.cs`. The sandbox shares the
  game process. Virtual profile storage and save guards cover game APIs. A third-party mod
  that writes directly to its own files remains outside this boundary.
- `trainmode/Refight/` reopens the precombat snapshot in practice only. A refight belongs
  to the originating run object. Stored trial IDs and replay parents survive reload.
- `trainmode/Core/StateTrialStore.cs` stores states and trials outside vanilla saves.
  `TrialComparison` selects matching histories and scored samples. Trial source and
  replay status determine eligibility independently of the human-readable label.
- `tests/liveverify/TrainModeIsolationChecks.cs` exercises six injected setup failures
  on a non-saving profile. `TrainChoiceParityChecks.cs` covers merchant discounts, hooks,
  duplicate upgrades and rest effects.
- `trainmode/Staging/` — `StagingController.cs`, `StagingPatches.cs`, `NStagingScreen.cs`.
- `trainmode/WhatIf/` — `WhatIfContext.cs`, `WhatIfPatches.cs`, `NWhatIfPanel.cs`.
- `trainmode/MapPredictor/` — `MapNodePredictor.cs`, `MapPredictorPatches.cs`, `NMapNodePredictorPanel.cs`.

The small runtime/toggle boilerplate is deliberately duplicated per mod ("completely separate"
was the design goal); keep the copies textually close so diffs stay reviewable.
`scripts/build.ps1` builds both (`-Only <id>` to limit); `scripts/package.ps1` archives both.

Keep game-independent logic in `layout/`. If map rendering grows further, split model extraction
and rendering into separate `Map/` files without moving reflection or patch lifecycle back into
feature code.

## Map data model (reference for the minimap work)

Decompile these when touching the map feature (see the classes for exact private
field names — they are what we reflect into):
- `NMapScreen` — on-screen map. `_mapPointDictionary` (`Dictionary<MapCoord,
  NMapPoint>`) is every on-screen point; `_mapContainer`/`_points` are the node
  parents; `_targetDragPos` is the scroll target (the container's `Position.Y`
  lerps toward it every frame and is clamped to `[-600, 1800]` — setting
  `_mapContainer.Position` directly does nothing). There is **no zoom field**.
- `ActMap` / `MapPoint` / `StandardActMap` — the data model. `MapPoint.coord`
  (`MapCoord{col,row}`), `MapPoint.PointType` (`MapPointType`), `MapPoint.Children`
  / `parents` (edges). Enumerate `GetAllMapPoints()` ∪ `StartingMapPoint` ∪
  `BossMapPoint` (∪ `SecondBossMapPoint`).
- Live run access: `RunManager.Instance` → private prop `State` (`RunState`,
  implements public `IRunState`) → `.Map`, `.CurrentMapCoord`, `.VisitedMapCoords`.
- `MapPointType` enum: `Unassigned, Unknown, Shop, Treasure, RestSite, Monster,
  Elite, Boss, Ancient`.
