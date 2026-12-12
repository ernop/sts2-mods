# stsmod2: agent entry point

Four independent, non-gameplay-altering Slay the Spire 2 mods (Godot 4, C#, Harmony):

- **One-Page Map**, id `flatmap`, source `flatmap/`. Public Steam Workshop item (`3776618284`).
- **DeckView**, id `deckview`, source `deckview/`. Public Steam Workshop item (`3776619975`).
- **Play Fast**, id `playfast`, source `playfast/`. Public Steam Workshop item (`3848440255`).
- **Training Mode**, id `trainmode`, source `trainmode/`. Practice-only staging, isolated What-If and refights, and public map estimates (local / unreleased on Workshop).
- **The Bellbound**, id `bellbound`, source `bellbound/`. Local-only experimental playable character mod (`affects_gameplay: true`) — **never package into `dist/` or upload to GitHub Releases or Steam Workshop**.

Remote: [ernop/sts2-mods](https://github.com/ernop/sts2-mods), public.

| Document | Contents |
|---|---|
| [README.md](README.md) | What each mod does, controls, compatibility target |
| [docs/requirements.md](docs/requirements.md) | Product requirements and invariants |
| [DEVELOPMENT.md](DEVELOPMENT.md) | Toolchain, decompiling the game, compatibility preflight, strict vs public builds |
| [PUBLISHING.md](PUBLISHING.md) | Release gates, packaging, GitHub Release, Workshop upload |
| [docs/screen-system.md](docs/screen-system.md), [docs/vanilla-parity.md](docs/vanilla-parity.md) | Game internals the map relies on |

## Test & verify

### Fast pre-release gates (~6s, required before packaging/pushing)

```bash
pwsh ./scripts/build.ps1                                                # builds all 5 mod DLLs
dotnet run --project layout/layouttest.csproj --configuration Release   # last line: ALL GATES PASSED
python3 scripts/check-metadata.py                                       # metadata OK: ...
scripts/verify-hooks.sh                                                 # ALL HOOKS & INVARIANTS PASSED
```

`scripts/verify-hooks.sh` runs `scripts/verify-invariants.ps1`, which verifies every hook in `sts2.dll`,
100% `HookCatalog` sync across all 4 main mods, every `Transform2D.Inverse()` caller in `Screens.Map` / `Cards`,
`NGridCardHolder` inheritance invariants, every PlayFast `WaitRule` IL wait count, Training Mode's
`RunRngType`/`PlayerRngType`/`RoomSet`/`RelicGrabBag` & `GeneratedGuideData.cs` coverage invariants,
compiled DLL `HookCatalog`/`CompiledReferences`/Harmony binding audits across all 5 mods (Section 12),
vanilla method-body fingerprints for `Prefix => false` overrides in `scripts/vanilla-override-fingerprints.json` (Section 13),
and `bellbound/tools/verify_bellbound.ps1` (Section 14).

**Invariant rule when mutating vanilla state:** Whenever mutating a vanilla Godot/STS2 node's transform
(`Scale`, `Position`, `PivotOffset`), visibility, pooling reset, or async wait count — or adding a UI
overlay or sandboxed state swap — add both:
1. A static `sts2.dll` consumer/invariant/hygiene check in `scripts/verify-invariants.ps1`, and
2. A live assertion/scenario in `tests/liveverify/` using `LiveVerifyContext` (`AssertNotOccludedAt`, `AssertActiveScreen`, `AssertGameStateUnchanged`, real button clicks).

Prefer STS2's public lifecycle, overlay (`IOverlayScreen`/`NOverlayStack`), screen-context (`ActiveScreenContext`), and `Cmd` APIs over private reflection so mods survive game updates cleanly.

## Install / clean local `mods/`

Close Slay the Spire 2 first; the running game has the mod DLLs loaded.

```powershell
pwsh ./scripts/build.ps1 -Install      # build & copy into <game>/mods/<id>/
pwsh ./scripts/build.ps1 -CleanLocal   # remove <game>/mods/<id>/ so Workshop builds load cleanly
```

For Training Mode alone on Linux, `./scripts/install-training-mode.sh` checks the installed
game version, builds the public variant and verifies the copied manifest and DLL. An optional
game folder selects a specific installation. This command does not publish anything.

### Playing the Workshop builds

The game loads only the Workshop items that Steam returns from `SteamUGC.GetSubscribedItems`
(`ModManager` in `sts2.dll`). Two things keep an item out of that list even when its files are
in `steamapps\workshop\content\2868840\<item>\`:

- **Not subscribed.** Being the creator does not subscribe you, and a Workshop upload leaves the
  files on the uploading machine.
- **"Disabled locally".** Steam's per-machine switch, stored as `"disabled_locally" "1"` in
  `Steam\userdata\<accountid>\ugc\2868840_subscriptions.vdf`. The game's Steam library (UGC
  interface v020) cannot clear it, but unsubscribing and resubscribing writes a fresh entry with `0`.

If the same id is also in `<game>\mods\<id>\`, the game loads whichever copy has the higher
version (local wins a tie), so a stale local copy does not block a newer Workshop build.

On the Surface laptop on 2026-11-22, One-Page Map was not subscribed and DeckView was subscribed
but disabled locally, so the game ran old hand-installed copies (0.4.1 / 0.2.1) from `mods\`.
Subscribing to One-Page Map, resubscribing to DeckView (both through the Steamworks API, run as
app 2868840), and deleting the `mods\` copies made the game load 0.6.3 and 0.3.3 from the Workshop.

## After a game update

Run `python3 scripts/bump-version.py --game-version <X.Y.Z> --bump all` to bump versions and update
manifests/docs consistently (and update `changeNote` in `workshop/*-workshop/workshop.json`).
Rebuild and reinstall even when no mod code changed. The compiled DLLs call the game's public
methods by exact signature, so an update that changes one breaks an old build: the startup
preflight then turns that mod off with a `DISABLED` log line. (Before that check existed, STS2
v0.113.0 changed `NHotkeyManager`'s hotkey methods and the v0.110.1 One-Page Map build left the
map stuck open, 2026-11-12.) If Section 13 of `scripts/verify-invariants.ps1` flags changed vanilla
method bodies behind a `Prefix => false` override, decompile and audit those overrides before
refreshing `scripts/vanilla-override-fingerprints.json` with
`pwsh ./scripts/verify-invariants.ps1 -UpdateFingerprints`. After uploading to Workshop, verify
Mega Crit's automated review result with `./tools/mod-uploader/ModUploader status -w workshop/<id>-workshop`,
and follow `PUBLISHING.md`, "Updating later".

## Ship first + mandatory post-release live verification (updated 2026-12-05)

Push, create GitHub Releases, and upload Steam Workshop updates directly once the fast static
gates (`layouttest`, `check-metadata.py`, `scripts/verify-hooks.sh`) pass — do not block
releases on live game launches.

**Immediately after releasing** (and cleaning any stale local `mods/` copies with
`pwsh ./scripts/build.ps1 -CleanLocal`), run the live in-game verification suite so real
interactive bugs are caught immediately against the shipped public DLLs:

```bash
python3 scripts/verify-live.py --use-built   # verifies the exact shipped DLLs immediately
python3 scripts/verify-live.py               # verifies Workshop builds once Steam syncs
```

If any live check fails, treat it as an active ship-stopper and publish an immediate fix.
