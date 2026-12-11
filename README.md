# One-Page Map, DeckView, Play Fast & Training Mode — Slay the Spire 2 Mods

Four independent, non-gameplay-altering UI & practice mods for **Slay the Spire 2** (`v0.115.0`). Install
any combination — none alters your real-run RNG, cards, routes, combat outcomes, rewards, or saves,
and none requires any other mods.

- **One-Page Map** — See the entire act map on one screen with no scrolling.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284) · [Details](#one-page-map)
- **DeckView** — Zoom out deck screens to see more cards at once; hover to read full size.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975) · [Details](#deckview)
- **Play Fast** — Remove dead-air pauses, slow fades, and unskippable UI locks while keeping enemy
  attacks readable.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255) · [Details](#play-fast)
- **Training Mode** — Deliberate practice & decision analysis inside live runs without spoilers or
  save-scumming: combat/event staging, detached alt-seed fights, counterfactual What-If & visual
  shop-package simulators, post-combat debriefs, and map hover ex-seed odds.
  [Details](#training-mode)

---

## One-Page Map

**[Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284)**

![One-Page Map — Vanilla vs. Mod](docs/images/flat-map.png)

![One-Page Map — Full Screen](docs/images/flat-map-full.png)

### What it does
- **Whole act at a glance:** Fits every floor from the start room to the boss (including two-boss
  acts) onto one screen so you can plan your full route without scrolling.
- **Easier-to-read icons:** Keeps the game's original room icons and adds colored outlines by room
  type so you can tell fights, elites, shops, rests, treasures, and `?` rooms apart at smaller
  scale.
- **Clear route cues:** Rooms you can travel to right now pulse with a white border (including
  relic effects like Wing Boots). Visited `?` rooms display the room type they turned out to be, and
  hovering an entry in the legend highlights all rooms of that type.
- **Everything from the vanilla map still works:** Legend, animated bosses, map drawing and
  erasing, quest markers, visited-room tooltips, ink circles, current-position marker, and
  multiplayer votes/cursors all work as normal.

### Options
Three checkboxes in the bottom-left corner let you customize the view (choices are remembered
between runs):

- **Flat map** *(on by default)* — Switches between the one-page view and the game's normal
  scrolling map whenever you want to compare or go back.
- **Compress** *(on by default)* — Smooths horizontal spacing and draws gentle curved paths so
  branches are cleaner and easier to trace, without changing which rooms connect or adding path
  crossings. Uncheck it to keep the game's original column positions with straight paths.
- **Hide unreachable nodes** *(off by default)* — Fades out rooms and paths you can no longer reach
  from your current position so only the routes still open to you stand out.

### Controls
- **M** or the top-bar map button — Open or close the map.
- **F** *(while the map is open)* — Flip between One-Page Map and the standard scrolling map.
- **ESC** / Back — Close the map.
- Works with mouse, keyboard, and controller.

---

## DeckView

**[Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975)**

![DeckView](docs/images/deck-view.png)

### What it does
- **See more of your deck at once:** Shrinks cards in deck-browsing screens so more rows and
  columns fit on screen without scrolling.
- **Full-size hover preview:** Hover over any shrunk card to enlarge it back to full size so card
  text stays easy to read.
- **Where it applies:** Deck view, draw / discard / exhaust piles, Card Library, and deck
  card-selection screens (such as Smith, Transform, Remove, Enchant, and pile selection).
- **What stays normal size:** Your combat hand, card inspect popup, card rewards, shop,
  choose-a-card screens, unlocks, and card bundles are left untouched.

### Options & controls
- **Mini-cards** checkbox *(on by default, remembered between runs)* — Shown at the bottom-left of
  every affected screen (and in the Card Library sidebar) to toggle between shrunk and normal card
  sizes at any time. Automatically hides when you peek at combat during card selection.
- **T** — Hotkey to toggle mini-cards on or off while viewing an affected screen (ignored while
  typing in search boxes).
- **U** — Hotkey to toggle **Show Upgrades** on card-grid screens with an upgrades checkbox
  (ignored while typing in search boxes).
- **Settings → General** options *(remembered in `user://deckview.cfg`, no other mods required)*:
  - **DeckView: Persistent multi-sort** *(on by default)* — Keeps your Deck View sort order and
    direction across repeated openings and sessions, fixes secondary **Obtained** and **Cost**
    sorting (e.g. sort by **Card Type**, then within each type by **Obtained** or **A - Z**), fixes
    the sort direction arrow orientation, and marks active `1st` / `2nd` sorters and `rev`
    (descending) state.
  - **DeckView: Selection highlight & counter** *(off by default)* — Strengthens the cyan selection
    outline on card-selection screens and shows a live chosen count (e.g. `8 / 10 selected`) next
    to the prompt.
- Works with mouse, keyboard, and controller.

---

## Play Fast

**[Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255)**

![Play Fast](docs/images/play-fast.png)

### What it does
- **Combat & End Turn:** Removes dead-air pauses at combat start and turn switches (`E` jumps
  straight into enemy moves and straight back into drawing your next hand), rapid-fades turn
  banners, trims per-enemy wrapper delays while keeping enemy attack animations readable, and
  speeds up card draw, shuffles, powers, potions, orbs, and status previews.
- **Game Over & Post-Run:** Speeds up the death dissolve, score lines, badges, unlock bar,
  discoveries, and return-to-menu / Timeline transitions so **Continue** and **Main Menu** unlock
  in under a second.
- **Rooms, Rewards & Transitions:** Speeds up room fades, map travel, start-of-act map scroll,
  post-combat reward delay, campfire rest/smith, shop open/close, events, and treasure animations.
  Leaves the `0.35s` card-reward accidental-click guard untouched.

### Options
Three independent toggles under **Settings → General** (placed right below vanilla **Fast Mode**,
remembered in `user://playfast.cfg`, no other mods required; all on by default):

- **Play Fast: Combat & End Turn**
- **Play Fast: Game Over & Post-Run**
- **Play Fast: Rooms, Rewards & Transitions**

---

## Training Mode

### Vision & product goals
- **Deliberate practice inside live runs:** High-ascension runs make it hard to separate variance from
  avoidable mistakes when every fight happens only once. Training Mode lets you practice upcoming
  combats, test alternative lines, and evaluate close card, shop, or rest decisions directly from
  your active run — without save-scumming, restarting runs, or altering real outcomes.
- **Strict zero real-seed leakage:** Never peek at the real seed's upcoming draw order, enemy
  intents, variable spawns, potion/card rewards, relic grab-bag order, or future `?` room outcomes.
  Every practice fight and counterfactual simulation runs on freshly randomized alternative seeds,
  while map tooltips calculate exact odds strictly from canonical Act pools and public run history.
- **Cross-run empirical feedback:** Record every state snapshot, simulated trial, counterfactual
  alternative, and real combat result locally outside game saves so you can inspect the full
  range of HP loss, turn counts, and potion usage across `Session`, `Exact`, and `±5 HP` matches,
  then debrief how the real fight performed relative to your practice distribution.
- **Low-friction room flow:** Stage Combats and regular `?` Events before internal RNG runs while
  letting Shops, Rest Sites (campfires), Treasure rooms, Act-start Ancients, and the post-Act-3
  Architect enter directly without intermediate prompts.

### What it does
- **Combat & Event Pre-RNG Staging + Outcome Spread:** Intercepts singleplayer Combats and
  regular `?` Events *after* floor commit and *before* any real-seed enemy, composition, or event
  RNG executes.
  Shows DLL-extracted enemy HP, starting powers, AI move state machines, cooldowns, and public
  potion/rarity/gold odds alongside an interactive outcome spread dot plot and sortable trial table.

  ![Training Mode — Combat Staging & Historical Outcome Spread](docs/images/trainmode-staging.png)

- **Detached Alternative-Seed Practice:** Practice any Combat or Event repeatedly inside an
  isolated sandbox on fresh alternative seeds with a compact upper-right `Training: alt seed | End Test`
  pill tucked neatly beside the version/hash info, leaving real HP, potions, gold, deck, relic
  counters, and `current_run.save` byte-for-byte untouched until you click **Enter Real ...** once.

  ![Training Mode — Detached Alt-Seed Practice Combat](docs/images/trainmode-sandbox-combat.png)

- **Decision-Point What-If & Last Card Choice Simulator:** Adds an upper-right **Simulate Fight...**
  launcher to Card Rewards, Rewards Screen, Rest Sites, and Events — plus **What If Last Card
  Choice?** directly inside combat staging — so you can compare hypothetical card adds, swaps,
  skips, upgrades, or rest vs. smith lines across independent per-target tables for the Act Boss and
  every public-legal Elite or Hallway encounter.

  ![Training Mode — What If Last Card Choice Counterfactual](docs/images/trainmode-last-choice.png)

- **Direct Shop Entry & Visual Multi-Item Shop Package Simulator:** Enter Merchant Shops directly
  with zero intermediate staging screen, then click **Sim Shop Package...** in the upper-right to
  compose full multi-item purchase packages (combining multiple stocked cards, relics, potions, and
  card removal with live gold and potion-slot budgets and optional custom starting HP) before
  simulating against any target enemy.

  ![Training Mode — Direct Merchant Shop Entry with Upper-Right Launcher](docs/images/trainmode-shop-room.png)

  ![Training Mode — Visual Multi-Item Shop Package Simulator](docs/images/trainmode-shop-sim.png)

- **Post-Real-Fight Debrief:** Finishing the real combat docks a non-blocking **Real Fight Debrief**
  card on the Rewards screen with a `REAL` marker plotted over your simulated HP-loss distribution,
  a highlighted `REAL (Actual)` comparison row, and an expandable **Full Table** overlay.

  ![Training Mode — Post-Real-Fight Debrief](docs/images/trainmode-debrief.png)

- **Map Hover Ex-Seed Predictor:** Hovering any map node on either the Classic Map or One-Page Map
  displays exact ex-seed room-type odds, weak/regular hallway breakdowns, Elite pool probabilities
  (respecting non-repeat & shared-tag rules), and remaining eligible events computed strictly from
  public Act pools, `MapPointHistory`, and `UnknownMapPointOdds`.

  ![Training Mode — Map Hover Ex-Seed Predictor](docs/images/trainmode-map-predictor.png)

### Zero-leak & cross-run store
- All practice and What-If fights execute inside an isolated `RunState` + detached `NRun` with all
  12 `RunRngType` streams, all 4 `PlayerRngType` streams, `RelicGrabBag`, and `ActModel._rooms`
  re-seeded to randomized alternative seeds, and `SaveManager` / `AchievementsHelper` / replay writers
  blocked. Real HP, potions, gold, deck, relic counters, RNG state, and `current_run.save` are left
  byte-for-byte untouched.
- Canonical state snapshots and real/sim/What-If trial records are saved outside game saves under
  `user://trainmode_store/` (`states.jsonl` and `trials.jsonl`) to power cross-run `Exact` and
  `±5 HP` comparisons.

### Options
Three toggles under **Settings → General** (remembered in `user://trainmode.cfg`; all on by default):

- **Training Mode: Room Staging**
- **Training Mode: What-If Simulator**
- **Training Mode: Map Hover Predictor**

---

## Install

### Steam Workshop *(recommended)*
1. Subscribe to [One-Page Map](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284),
   [DeckView](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975),
   and/or [Play Fast](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255).
2. Launch Slay the Spire 2 using **Play with Mods**.
3. Enable the mod(s) in the **Mods** menu and restart when prompted.

### Manual install
Download the release archive(s) from
[GitHub Releases](https://github.com/ernop/sts2-mods/releases) and extract into your game's `mods`
folder:

```text
Slay the Spire 2/
└── mods/
    ├── flatmap/
    │   ├── flatmap.dll
    │   └── flatmap.json
    ├── deckview/
    │   ├── deckview.dll
    │   └── deckview.json
    ├── playfast/
    │   ├── playfast.dll
    │   └── playfast.json
    └── trainmode/
        ├── trainmode.dll
        └── trainmode.json
```

### Compatibility
Built and tested for **Slay the Spire 2 `v0.115.0`**. If a future game update changes something a
mod relies on, that mod detects the mismatch on startup, disables itself automatically, and leaves
the standard game UI intact until an updated build is released.

---

## For developers

Requires the .NET 9 SDK, PowerShell (`pwsh` on Linux or Windows PowerShell), and an installed copy of
Slay the Spire 2:

```powershell
pwsh ./scripts/build.ps1 -Install
```

Run `scripts/verify-hooks.sh` to validate all game hooks and `sts2.dll` IL invariants, and
`python3 scripts/verify-live.py` to run the live in-game verification harness against the active
run. See [`DEVELOPMENT.md`](DEVELOPMENT.md) for toolchain and decompilation,
[`docs/requirements.md`](docs/requirements.md) for the product specification, and
[`PUBLISHING.md`](PUBLISHING.md) for release packaging.

## License

MIT License ([LICENSE](LICENSE)). Slay the Spire 2 and its assets are owned by Mega Crit.
