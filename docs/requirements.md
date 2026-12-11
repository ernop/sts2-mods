# FlatMap, DeckView, Play Fast & Training Mode — requirements & product spec

Living record of everything these mods are meant to do, gathered across development. Status tags:
**[done]** shipped & in the build, **[done*]** shipped but wants in-game verification/tuning,
**[todo]** requested, not yet built.

The repo hosts four independent Slay the Spire 2 (`v0.115.0`, Godot 4 + C# + Harmony) mods:
**FlatMap (One-Page Map)** (`flatmap/`), **DeckView** (`deckview/`), **Play Fast** (`playfast/`),
and **Training Mode** (`trainmode/`).
(Pre-0.2.0 builds bundled the map inside `deckview`; they are now completely separate assemblies.)
Companion docs: `DEVELOPMENT.md` (build + decompile), `PUBLISHING.md` (release packaging),
`docs/screen-system.md`, and `docs/vanilla-parity.md`. Cross-cutting policies in "Invariants"
below are mandatory.

---

## 1. Product goals

- **Mini-cards:** STS2 draws deck-like screens at a size where few cards fit. Shrink them so more of
  the deck is visible at a glance; hovering a card still pops it to full size.
- **Map:** the game's map is a tall vertical scroll. Offer a compact, glance-able, whole-act-on-one-
  screen alternate view that is provably the *same* map — just laid out better.

---

## 2. Mini-cards (deck views)

- **[done]** Shrink cards in: deck view, draw/discard/exhaust piles, card library, deck card-select
  — scoped strictly via an **`NCardGrid` ownership allowlist** (`GridOwnership`: `InitGrid` depth
  counter + `NCardGrid` ancestor check), replacing the fragile screen denylist.
- **[done]** Leave at normal size: combat hand, inspect popup, choose-a-card, card-reward, unlock,
  shop, card-bundle, and any future/modded non-grid screens.
- **[done]** **Unified single-owner pointer hover** (`GridHoverGate`): on mini grids in pointer
  mode, rogue mouse-triggered `NGridCardHolder.OnFocus` / `NCardHolder.OnUnfocus` callbacks from
  overlapping enlarged hitboxes are suppressed and `GridHoverGate` drives both hover and unhover
  atomically from resting `SmallScale` slots (instant 0s hover/unhover, zero flicker, zero stuck-big
  cards, zero idle work on hidden grids). Controller/keyboard navigation runs 100% vanilla.
- **[done]** Visible **"Mini-cards" toggle** on **every shrunk screen family**, consistently in
  the bottom-left:
  - Deck/simple view (`NCardsViewScreen`) and Upgrade/Transform selection
    (`NDeckUpgradeSelectScreen`, `NDeckTransformSelectScreen`): tightly paired in the bottom-left
    gutter right above vanilla `%Upgrades` (*View Upgrades*), leaving vanilla's node untouched
    (settled 2026-11-20: left gutter is the only cross-screen collision-free corner that never
    overlaps 4+ row decks or `Confirm`/`CombatPiles`), with per-screen live measurement of box,
    bold label font (`kreon_bold_glyph_space_one`), STS2 gold text color (`#EFC851`, sampled from
    the sibling label with `#EFC851` default on standalone screens), and box-to-label gap
    (~38.4 px box, ~20 px bold font, ~5 px gap, painted box left edges aligned pixel-for-pixel).
  - Combat card-select screens (`NCombatPileCardSelectScreen`, `NSimpleCardSelectScreen`): stacked
    above `%DrawPile` when visible, otherwise bottom-left.
  - Other selection screens (`NDeckCardSelectScreen`, `NDeckEnchantSelectScreen`) and
    draw/discard/exhaust piles (`NCardPileScreen`): bottom-left below `BackButton`/`Close`.
  - All 6 `NCardGridSelectionScreen` subclasses place the toggle behind full-screen confirmation
    preview overlays (`PreviewContainer` / `Upgrade*PreviewContainer` / `Enchant*PreviewContainer`)
    and register it with `_peekButton` so Peek hides it alongside the grid.
  - Card library (`NCardLibrary`): inside the sidebar filter cluster (`BottomVBox`) with isolated
    per-screen metrics (never leaking sidebar metrics to deck/selection screens).
  - **On by default**, responsive on resize and anchor visibility changes, mouse clicks do not
    leave a keyboard/controller focus rectangle stuck around the toggle, hotkey **T** (guarded
    against text-input focus such as Card Library search, modifiers, transitions, and modals).
    Rebuilds live even when a grid has `CanScroll == false`. Persisted in `user://deckview.cfg`.
- **[done*]** **Selection highlight & chosen counter** (`SelectionEnhancer`, controlled by
  `DeckView: Selection highlight & counter` in Settings → General, **default off**, persisted in
  `user://deckview.cfg` as `[deck] enhanced_selection`):
  - Strengthens `NCardHighlight`'s cyan SDF outline (`width` `0.075` → `0.145` with slightly
    brighter cyan tint) strictly on `NCardGridSelectionScreen` grids (never combat hand).
  - Appends a live chosen counter (e.g. `8 / 10 selected`) next to the selection prompt for
    multi-card selections across all 6 `NCardGridSelectionScreen` subclasses; hides cleanly during
    confirmation previews.
  - Restores `_highlightedCards` across `NCardGrid.InitGrid()` rebuilds (e.g. toggling mini-cards
    mid-selection).
- **[done*]** **Persistent multi-sort & gentle sort indicators** (`DeckSortController` +
  `DeckSortLogic`, controlled by `DeckView: Persistent multi-sort` in Settings → General,
  **default on**, persisted in `user://deckview.cfg` as `[deck] enhanced_sort` & `sort_order`):
  - Persists the Deck View (`NDeckViewScreen`) multi-sort priority stack and directions across
    repeated openings and sessions.
  - Fixes vanilla's multi-sort `Obtained` tiebreaker bug (vanilla read stale/empty `NCardGrid._cards`
    instead of true deck-pile order) and separates X-cost and unplayable costs after numeric costs.
  - Fixes vanilla's inverted/uninitialized sort arrow (`FlipV`) and gently indicates active `1st` /
    `2nd` priority and ascending vs `rev` (descending) state on the four Deck View sort buttons.
  - Clicking `#1` flips direction; clicking visible `#2` promotes preserving direction; clicking an
    inactive sorter promotes in ascending order while demoting `#1` to `#2`.

---

## 3. Map — the flat page (2026-11-19 architecture: in-place `NMapScreen`)

### Structure & integration (settled decision 2026-11-19)
- **[done]** Drives the **real `NMapScreen` in place** instead of maintaining a parallel
  `MiniMapScreen : ICapstoneScreen` or borrowing/reparenting vanilla controls (`_mapLegend`,
  `Drawings`, `_drawingTools`). Rationale: eliminates the global `M` hotkey hijack, broken
  `NMerchantRoom` shop-music signals, node-reparenting fragility, static boss fallback, missing
  visited-room history hover tips, missing multiplayer votes/pings/cursors, and per-frame redraws;
  every vanilla lifecycle, input, signal, VFX, and controller path stays 100% native.
- **[done]** Layout is **VERTICAL — the vanilla map's own orientation** (floors run bottom→top,
  start at the bottom, boss / second boss at the top). Every live `NMapPoint` is placed & scaled
  in place into a single viewport-responsive screen (no scrolling, no 3s start-of-act scroll tween,
  act banner & first-run FTUE preserved), with weighted row spacing (Start 1.25×, Boss-converge
  1.62×, top clearance `topBar.Size.Y + 30f`), a balanced widescreen aspect-ratio cap
  (`laneSpacing <= rowStep * 1.82f`), vanilla-matched checkbox sizing (38.5 px box / 28 px font),
  and `Compress` (**on by default**, 2026-11-19):
  - **Compress ON (default):** smooth continuous vertical-rail & curvature QP layout
    (`MapLayout.AssignSmoothX`) with rim-fanned smooth cubic Bézier dashed footpaths (dead-straight
    vertical dashes when `|dx| < 2px`, smooth S-curves on forks/merges/fans; supports single-boss
    and two-boss acts via pinned Start/Boss/SecondBoss spine).
  - **Compress OFF:** exact 1:1 vanilla columns with straight dashed footpaths (same calm aspect
    ratio, connectivity untouched).
- **[done]** Native `NMapDrawings` keeps its vanilla `Size` untouched and receives an exact affine
  `(Position, Scale)` transform aligning vanilla node bounds onto flat node bounds, so strokes,
  erasing, co-op remote cursors, and `F`-mode flips align cleanly without reparenting.
- **[done]** `NMapShareButton` temporarily restores Classic layout while taking a map screenshot
  and re-applies Flat mode automatically when done.
- **[done]** Light event-driven overlays on `NMapScreen` (`FlatBackdrop`, `FlatPathsLayer`,
  `FlatChromeOverlay`): zero per-frame redraws; bottom-left switches sit cleanly above `_backButton`
  with a fixed `"Flat map"` position across modes and automatic pure-black/pure-white text contrast
  against `Act.MapBgColor` vs. dark Classic backstop.

### Visuals & vanilla parity (`NMapScreen` in place, 2026-11-19+)
Since `0.6.0`, FlatMap renders directly on the live `NMapScreen` rather than a separate parallel
canvas:
- **[done]** **Background = the act's own map colour** (`Act.MapBgColor`) via `FlatBackdrop`
  while hiding `NMapBg` (`MapTopBg`/`MidBg`/`BotBg`) in Flat mode (restored in Classic mode).
- **[done]** **Coloured room-type outlines + natural interiors (Neon Rims):** Strips vanilla's
  parchment-blend shader (`map_color`) on `NNormalMapPoint._icon` in Flat mode so natural interiors
  stay crisp; tints each node's `_outline` mask in its room-type colour (or white pulsing frontier
  on travelable nodes when `IsTravelEnabled`), and restores vanilla materials/colors losslessly in
  Classic mode.
- **[done]** **Vanilla icons & animated bosses directly in place:** Uses live `NNormalMapPoint`,
  `NAncientMapPoint` (tinted in `Act.MapTraveledColor` dark ink), and `NBossMapPoint` /
  `SecondBossMapPoint` (live Spine animation / placeholder art, tinted `MapTraveledColor` in Flat
  mode).
- **[done]** **Size language:** Frontier normal nodes gently emphasized, elites scaled up (~1.35×),
  start enlarged (~1.35×), boss largest (~1.9×; two bosses slightly smaller to clear stacked rows).
- **[done]** **Native vanilla panels & behaviors inherited directly:** Vanilla `_mapLegend`,
  `NMapDrawings` + `%DrawingTools` (all `Transform2D.Inverse()` callers transpiled to
  `AffineInverse()` so draw/erase/controller match 0px in Flat mode), `NMapShareButton`
  (temporarily restores Classic for native map capture), `%QuestIcon` (Spoils Map / Fur Coat),
  `NMapCircleVfx` ink circles, `NMapNodeSelectVfx` click burst, visited-room
  `NMapPointHistoryHoverTip`, `NMapSelectFtue` (adjusted to scaled start visual center), and
  multiplayer votes/pings/cursors all run natively on the live `NMapScreen`.
- **[done]** **Current position marker:** Vanilla's live `NMapMarker` rotated to point at the left
  side of the current node, shrunk proportionally in Flat mode (`HideMapPoint` tweened `.FromCurrent()`
  instead of popping to `1.0`), and restored verbatim in Classic mode.
- **[done]** **Connections:** `FlatPathsLayer` draws edge-trimmed `DrawDashedLine` (or cubic
  Bézier S-curves when `Compress` is enabled) in `Act.MapTraveledColor` / `Act.MapUntraveledColor`,
  faded on dead paths when `Hide unreachable nodes` is enabled.
- **[done]** **Visited `?` rooms & quest badges:** Inherited natively from `NNormalMapPoint.UpdateIcon()`
  + live `%QuestIcon`; opt-in `Hide unreachable nodes` forward-BFS grays out dead branches.

### Controls, checkboxes & info panel
- **[done]** **Info panel (bottom-right):** Act name (`ActModel.Title`), rendered cleanly inside
  `FlatChromeOverlay`.
- **[done]** **Three bottom-left checkboxes (`FlatChromeOverlay`):** **Flat map** *(on by default,
  visible in both Flat and Classic mode at a fixed position)*, **Compress** *(on by default,
  visible in Flat mode)*, and **Hide unreachable nodes** *(off by default, visible in Flat mode)*,
  persisted in `user://flatmap.cfg` with automatic foreground contrast against dark/light act colors.
- **[done]** **Standard map controls & keys:** **M** / top-bar map button / ESC / controller back
  open and close `NMapScreen` cleanly in whichever mode is active (`Open` skips the classic scroll slide
  when Flat mode is active). **F** flips Flat ↔ Classic in place while the map is open. All controls
  and `ToggleSwitch` styling match STS2's UI metrics.

### Compaction algorithm
- **[done]** **Hard invariant:** every layout preserves each floor's column order and minimum lane
  separation (`x[i+1] - x[i] >= 1.0`, so zero overlaps and zero added crossings; connectivity is
  never modified). A runtime assert (`LayoutInvariants.CheckContinuous`) refuses to draw an illegal
  layout.
- **[done]** **Continuous smooth vertical-rail & curvature QP (2026-11-19, `ContinuousMapLayout` /
  `MapLayout.AssignSmoothX` in `layout/MapLayout.cs` — shipped in `flatmap` 0.6.0 as `Compress` ON,
  default ON).** Replaced discrete integer DP as the active `Compress` layout after side-by-side
  evaluation showed integer quantization caused jagged 3-floor bends and lopsided forks, while
  uncapped ultrawide horizontal stretching flattened diagonals into ~76° slashes. Solved via
  adaptive-restart FISTA with exact O(k) PAV isotonic-separation projection per row:
  - **Hard:** exact connectivity, strict within-row order with `>= 1.0` separation (0 overlaps,
    0 added crossings), canonical `(Row, Col)` determinism (bit-for-bit order-independent), and
    aligned Start / Boss / SecondBoss spine (`x = 0`).
  - **Soft:** pseudo-Huber vertical-rail pull on body edges (snaps near-vertical chains dead-straight),
    Euler–Bernoulli second-derivative curvature penalty `(x_{r+1} - 2x_r + x_{r-1})^2` across 3-floor
    through-paths (eliminates sawtooth zigzags and centers forks/merges), `UnlinkedGap = 1.15` subtle
    visual separation between adjacent rooms that share neither parent nor child, and gentle compactness.
  - **Rendering (`FlatMapLayoutEngine` + `FlatPathsLayer`):** `laneSpacing <= rowStep * 1.82f` calm
    aspect-ratio cap across 16:9 and 21:9 displays, paired with shoulder-exiting, chord-relative
    cubic Bézier S-curve dashed paths (arc-length parameterized for uniform dashes; rim exits up to
    56°/52° with bounded 10°/14° tangent bend off the rim-to-rim chord and monotonic Y clamping so
    wide diagonals never flatten into horizontal shelves; straight vertical dashes when
    `|dx| < 2px`). Cuts mean through-turn angle from 50.5° → 29.5° (-70.7% bend energy) with 0
    illegal, 0 crossing regressions, 0 spine misalignments, and 0 order leaks across 300 random maps
    and captured real acts.
- **[done]** **Discrete exact DP optimizer (2026-11-16, `OptimalLayout` / `MapLayout.AssignLanes`)**
  remains kept and regression-tested in `layout/MapLayout.cs` (500 + 300 + 200 property/fan/two-boss
  tests). `dotnet run --project layout/layouttest.csproj -- viz-file <dump>` inspects any level
  (make a dump from a run save with `scripts/save2dump.py <current_run.save>`).

---

## 4. Invariants & policies (mandatory)

- **Preflight and disable safely.** Validate every private/string-named hook, and every game
  member the compiled code references, before patching.
  Missing members or setup failures log a clear incompatibility and preserve the vanilla UI;
  never leave a partially enabled feature.
- **View-only / connectivity sanctity.** Never modify the real map's data or nodes; the moves we draw
  ARE the vanilla player's moves. We only reassign *display lanes*. Never overlap two nodes (would
  hide a choice). A runtime assert crashes rather than draw an illegal layout.
- **Never persist to the game's save.** Each mod keeps only its own preference file:
  `user://flatmap.cfg`, `user://deckview.cfg`, `user://playfast.cfg`, and `user://trainmode.cfg`.

---

## 5. Training Mode (`trainmode/`) — non-game-impacting zero-leak trainer

- **[done]** **Combat & Event pre-RNG staging (`Staging/`):** Hooks `RunManager.EnterRoomInternal` on
  singleplayer `CombatRoom` and regular `?` `EventRoom` commits before enemy/composition/event
  RNG executes (Shops, Rest Sites, Treasure rooms, Act-start Ancients, and the post-Act-3
  Architect enter directly without intermediate staging), renders
  `NStagingScreen` with DLL-extracted monster/event guides (`scripts/generate-guides.ps1` ->
  `GeneratedGuideData.cs` + runtime `GuideResolver`) and public odds, offers `"What If Last Card
  Choice?"` (`WhatIf/LastCardChoiceResolver.cs`), displays `Session` / `Exact` / `±5 HP` scoped
  outcomes (`NOutcomeRangeStrip` dot plot + `NTrialHistoryTable`), runs repeatable detached alt-seed
  fights via `DetachedSandboxRunner`, and releases to the real room once on confirmation.
- **[done]** **Post-Combat Debrief (`Staging/PostCombatDebriefHost.cs`):** Records real combat
  outcomes alongside staged/what-if baseline sims and renders a non-blocking left-docked
  `TrainModePostCombatDebriefCard` on `NRewardsScreen` / `NGameOverScreen` with a dedicated top-row
  cyan `REAL` diamond on `OutcomeDotPlot`, `REAL (Actual)` comparison row, and expandable
  `TrainModePostCombatDebriefOverlay`.
- **[done]** **Detached Sandbox Isolation (`Sandbox/`):** `SandboxSanitizer` serializes/restores a
  clean `RunState` clone (preserving multi-upgrades & enchantments) and re-seeds all 12 `RunRngType`
  streams, all 4 `PlayerRngType` streams, `RelicGrabBag`, and `ActModel._rooms` with fresh
  non-repeating alternative seeds; `RunContextSwapper` swaps `RunManager`, `CombatManager`,
  `ActiveScreenContext`, and `RootSceneContainer._currentScene` without destroying the real `NRun`;
  `SandboxGuards` blocks all `SaveManager`, achievements, replay, and game-over mutations while
  mounting a compact upper-right `Training: alt seed | End Test` pill aligned via
  `TrainModeStyle.ComputeUpperRightDockBounds`.
- **[done]** **Decision-Point What-If Simulator & Visual Shop Packages (`WhatIf/`):** Attaches a
  styled upper-right **Simulate Fight...** / **Sim Shop Package...** button (using
  `TrainModeStyle.ComputeUpperRightDockBounds` to sit cleanly below `TopBar` and left of
  `DebugInfo`) to Card Rewards, Rewards Screen, Shops (`NMerchantRoom` / `NMerchantInventory` with
  multi-item visual `NShopPackageBuilder`), Rest Sites, Events, and Combat Staging, supporting
  hypothetical mutations (`AddCard`, `UpgradeDeckCard`, `RemoveDeckCard`, `ObtainRelic`,
  `ProcurePotion`, `SpendGold`, `HealHp`, `SetHp`), custom starting HP, and independent per-target
  comparison tables across Act Boss and public-legal Elite/Hallway pools.
- **[done]** **Cross-Run State & Trial Store (`Core/RunStateRecorder.cs`):** Records immutable
  state snapshots (`states.jsonl`) and real/sim/what-if trials (`trials.jsonl`) under
  `user://trainmode_store/` (strictly disabled on non-saving/ephemeral test runs) to power `Exact`
  and `±5 HP` cross-run matching.
- **[done]** **Map Hover Ex-Seed Predictor (`MapPredictor/`):** Hooks `NMapScreen` and `NMapPoint`
  hover/focus in both Classic Map and FlatMap to display exact ex-seed room-type distributions,
  grab-bag encounter probabilities, non-repeating/shared-tag exclusions, and remaining eligible
  events without ever reading `ActModel._rooms` queues or `RunRngSet`.
- **[done]** **Settings (`UI/TrainModeSettings.cs`):** Three toggles under Settings -> General
  (`Room Staging`, `What-If Simulator`, `Map Hover Predictor`), persisted in `user://trainmode.cfg`.

---

## 6. Tooling & process

- **Build/decompile:** Native Linux & Windows cross-platform scripts (`pwsh ./scripts/build.ps1`,
  `pwsh ./scripts/package.ps1`, and `scripts/verify-hooks.sh` -> `verify-invariants.ps1` via
  `pwsh` + `ICSharpCode.Decompiler` or `ilspycmd`). See `DEVELOPMENT.md`.
- **Offline layout & sort harness** (`layout/`, no game): pure `MapLayout` algorithm, `DeckSortLogic`
  tests, invariant checker, metrics, and **viz tool** (`layouttest -- viz`).
- **Static `sts2.dll` invariant checks (`scripts/verify-hooks.sh`):** Validates all 250+ string
  hooks, 100% `HookCatalog` sync, every `Transform2D.Inverse()` caller in `Screens.Map` / `Cards`,
  `NGridCardHolder` non-override invariants, and exact `PlayFast` `WaitRule` IL call counts in ~3s.
- **Post-release live harness (`python3 scripts/verify-live.py`, `tests/liveverify/`):** Launches
  STS2 with a non-shipping test harness (never packaged), drives live drawing, toggles, sorting, and
  settings checks against the shipped DLLs without mutating user configs or `current_run.save`.
- **Reliability principle:** pure logic → offline tests; game integration & transforms → static IL
  consumer invariants + preflight + post-release live verification.
