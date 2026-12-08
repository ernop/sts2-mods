# One-Page Map, DeckView, Play Fast & Training Mode — Slay the Spire 2 Mods

Four independent, non-gameplay-altering UI & practice mods for **Slay the Spire 2** (`v0.114.0`). Install
any combination — none alters your real-run RNG, cards, routes, combat outcomes, rewards, or saves,
and none requires any other mods.

- **One-Page Map** — See the entire act map on one screen with no scrolling.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284) · [Details](#one-page-map)
- **DeckView** — Zoom out deck screens to see more cards at once; hover to read full size.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975) · [Details](#deckview)
- **Play Fast** — Remove dead-air pauses, slow fades, and unskippable UI locks while keeping enemy
  attacks readable.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255) · [Details](#play-fast)
- **Training Mode** — Zero-real-seed-leak room staging, detached alternative-seed practice fights &
  What-If simulator, and map hover ex-seed probability predictor. [Details](#training-mode)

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

### What it does
- **All-Room Staging & Alt-Seed Practice:** Intercepts singleplayer room entry *after* floor commit
  and *before* any real-seed room, monster, variable-composition, or event RNG runs. Displays
  DLL-extracted enemy HP, powers, move state machines, weights/cooldowns, potion/rarity/gold odds,
  and event options. Practice any fight, event, shop, or rest/boss scenario repeatedly in a detached
  sandbox under fresh randomized alternative seeds (with full HP/potion/gold/deck/relic diff summaries)
  until you click **Enter Real ...** to run the real room once.
- **Decision-Point What-If Simulator:** Adds a **Simulate Fight** button to Card Rewards, Rewards,
  Shops, Rest Sites, and Events so you can test hypothetical card adds/upgrades/removals, relics,
  potions, or rest vs. smith choices against the Act Boss or any public-legal Elite/Hallway encounter
  using fresh or paired alternative seeds.
- **Map Hover Ex-Seed Predictor:** Hovering over any map node (both Classic Map and One-Page Map)
  shows the exact ex-seed room-type percentages, weak/hard hallway pool breakdown, elite pool odds
  (respecting non-repeat & shared-tag rules), and remaining eligible events computed strictly from
  public Act pools, `MapPointHistory`, and `UnknownMapPointOdds` — never peeking at the real seed's
  pre-shuffled queues.

### Zero-leak & save invariance
- All practice and What-If fights execute inside an isolated `RunState` + detached `NRun` with all
  12 `RunRngType` streams, all 4 `PlayerRngType` streams, `RelicGrabBag`, and `ActModel._rooms`
  re-seeded to randomized alternative seeds, and `SaveManager` / `AchievementsHelper` / replay writers
  blocked. Real HP, potions, gold, deck, relic counters, RNG state, and `current_run.save` are left
  byte-for-byte untouched.

### Options
Four toggles under **Settings → General** (remembered in `user://trainmode.cfg`; all on by default):

- **Training Mode: Room Staging**
- **Training Mode: Stage Shop/Treasure/Rest**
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
Built and tested for **Slay the Spire 2 `v0.114.0`**. If a future game update changes something a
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
