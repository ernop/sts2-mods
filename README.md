# Slay the Spire 2 Mods

Independent UI and practice mods for **Slay the Spire 2** (`v0.115.0`). No other mods required; no gameplay changes.

- **One-Page Map** — Fits the entire act map on one screen.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284) · [Details](#one-page-map)
- **DeckView** — Shrinks cards in deck and pile screens; hover to read full size.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975) · [Details](#deckview)
- **Play Fast** — Cuts dead pauses and slow UI fades while keeping enemy attacks readable.
  [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255) · [Details](#play-fast)
- **Training Mode** *(local)* — Practice fights, compare decisions, replay encounters, and check map odds.
  [Details](#training-mode)

---

## One-Page Map

**[Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284)**

![One-Page Map — Vanilla vs. Mod](docs/images/flat-map.png)

![One-Page Map — Full Screen](docs/images/flat-map-full.png)

### What it does
- Shrinks the whole act map so it fits on one screen.

### Options
- **Flat map** *(default on)* — Toggle back to the normal map style *(hotkey: `F`)*.
- **Compress** *(default on)* — Smooths spacing and curves paths so the layout is cleaner and faster to read.
- **Hide unreachable nodes** *(default off)* — Fades out paths you can no longer reach.

---

## DeckView

**[Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975)**

![DeckView](docs/images/deck-view.png)

### What it does
- Shrinks cards in deck, pile, card-selection, and Card Library screens so more fit on screen at once. Hover a card to read it full size.

### Options
- **Mini-cards** *(default on)* — Toggle normal card size *(hotkey: `T`)*.
- **`U` hotkey** — Toggle **Show Upgrades** on card grids.
- **Persistent multi-sort** *(Settings → General, default on)* — Remembers your Deck View sort order, fixes secondary sorting, and shows `1st` / `2nd` / `rev` indicators.
- **Selection highlight & counter** *(Settings → General, default off)* — Stronger selection outline and chosen count (e.g. `8 / 10 selected`).

---

## Play Fast

**[Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255)**

![Play Fast](docs/images/play-fast.png)

### What it does
- Cuts dead pauses and slow UI fades while keeping enemy attacks readable.

### Options *(Settings → General, all default on)*
- **Combat & End Turn** — Turn switches, HP bars, banners, card draw, shuffles, powers, potions, and orbs.
- **Game Over & Post-Run** — Death dissolve, score/unlock tally, and Timeline transitions.
- **Rooms, Rewards & Transitions** — Intro logo skip, main-menu and room fades, map travel, campfires, shops, events, and rewards.

---

## Training Mode

Local single-player practice mod. Real run outcomes always stand; off in Daily Challenge.

### What it does
- **Room Staging** — Pause before fights to check enemy guides or practice on fresh seeds, then review a post-combat debrief.
- **What-If Simulator** — Test card rewards, shop packages, campfires, or your last card pick against upcoming fights.
- **Post-Fight Refight** — Replay a completed fight on its original seed or fresh seeds.
- **Map Hover Predictor** — Hover reachable map nodes for room odds from public pools.
- **Combat Monster Graph** — Hover enemies or portraits for their move pattern and odds.

### Options *(Settings → General)*
- All five features above *(default on)*.
- **Stage only elites and bosses** *(default off)* — Skip staging prompts for normal fights.
- **Stage ? events** *(default off)* — Also pause before regular `?` events to view guides or practice.

### Local install
- Linux: `./scripts/install-training-mode.sh`
- Windows: `pwsh ./scripts/build.ps1 -Only trainmode -Install -Public`

<details>
<summary>Earlier interface screenshots (labels and layouts have changed)</summary>

![Training Mode — Combat Staging & Historical Outcome Spread](docs/images/trainmode-staging.png)

![Training Mode — Detached Alt-Seed Practice Combat](docs/images/trainmode-sandbox-combat.png)

![Training Mode — What If Last Card Choice Counterfactual](docs/images/trainmode-last-choice.png)

![Training Mode — Direct Merchant Shop Entry with Upper-Right Launcher](docs/images/trainmode-shop-room.png)

![Training Mode — Visual Multi-Item Shop Package Simulator](docs/images/trainmode-shop-sim.png)

![Training Mode — Post-Real-Fight Debrief](docs/images/trainmode-debrief.png)

![Training Mode — Map Hover Ex-Seed Predictor](docs/images/trainmode-map-predictor.png)

</details>

---

## Install

- **Steam Workshop:** Subscribe to [One-Page Map](https://steamcommunity.com/sharedfiles/filedetails/?id=3776618284), [DeckView](https://steamcommunity.com/sharedfiles/filedetails/?id=3776619975), or [Play Fast](https://steamcommunity.com/sharedfiles/filedetails/?id=3848440255), launch with **Play with Mods**, and enable in the **Mods** menu.
- **Manual:** Extract a release zip from [GitHub Releases](https://github.com/ernop/sts2-mods/releases) into `<Slay the Spire 2>/mods/`.

Built for Slay the Spire 2 `v0.115.0`. Mods disable themselves cleanly if a game update breaks a hook.

---

## For developers

Requires .NET 9 SDK, PowerShell (`pwsh`), and Slay the Spire 2:

```powershell
pwsh ./scripts/build.ps1 -Install
```

See [`DEVELOPMENT.md`](DEVELOPMENT.md), [`docs/requirements.md`](docs/requirements.md), and [`PUBLISHING.md`](PUBLISHING.md).

## License

MIT ([LICENSE](LICENSE)). Slay the Spire 2 and its assets are owned by Mega Crit.
