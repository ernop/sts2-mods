# Publishing FlatMap, DeckView & Play Fast

FlatMap `0.6.8`, DeckView `0.3.8`, and Play Fast `0.1.2` target Slay the Spire 2 `v0.115.0`. Only publish DLLs
built against and tested with that game version. (The pre-0.2.0 combined mod shipped as id
`deckview`; since 0.2.0 the map lives in `flatmap` and `deckview` is the deck zoom only.)

## 1. Fast pre-release checks

On a machine with STS2 installed (Windows PowerShell or Linux `pwsh`):

```powershell
dotnet run --project layout/layouttest.csproj --configuration Release   # ALL GATES PASSED
python3 scripts/check-metadata.py                                       # metadata OK: ...
pwsh ./scripts/build.ps1
```

Verify every private hook, `HookCatalog` sync, and `sts2.dll` IL consumer invariant (runs in ~3s via `pwsh` + `ICSharpCode.Decompiler` or `ilspycmd`):

```bash
scripts/verify-hooks.sh
```

The expected successful load lines in `godot.log` start:

```text
[FlatMap] loaded — flat map view
[DeckView] loaded — card scale x0.6, padding 24px
[PlayFast] loaded — combat=True, gameover=True, rooms=True
```

If an update moved a hook, the affected mod logs `DISABLED`, applies no behavior, and the
vanilla UI continues. Do not publish that build for the new game version.

## 2. Build the installable zip

After the fast checks above:

```powershell
pwsh ./scripts/package.ps1
```

This creates `dist/flatmap-0.6.8-sts2-0.115.0.zip`, `dist/deckview-0.3.8-sts2-0.115.0.zip`,
`dist/playfast-0.1.2-sts2-0.115.0.zip`, and `dist/trainmode-0.1.1-sts2-0.115.0.zip` with SHA-256
files. Each archive contains `<id>/<id>.dll` + `<id>/<id>.json`.

Upload the files to a GitHub Release named `FlatMap 0.6.8, DeckView 0.3.8 & Play Fast 0.1.2 for STS2 v0.115.0`.
Never bundle `sts2.dll`, `GodotSharp.dll`, or `0Harmony.dll`.

## 3. GitHub discovery metadata

Repository description:

```text
Two UI-only Slay the Spire 2 mods: One-Page Map (whole act map on one screen) and DeckView (shrunk cards in deck grid views).
```

Repository topics:

```text
slay-the-spire-2  sts2  sts2-mod  godot  csharp  harmony  quality-of-life  deck  map
```

After publishing, set the repository website to the Steam Workshop page and link the GitHub
Release, Workshop page, and any Nexus listing from the README.

## 4. Steam Workshop

Download `ModUploader.exe` from
https://github.com/megacrit/sts2-mod-uploader/releases and run it once to create a workspace.

Copy into its `content/` directory:

- per mod: `flatmap/bin/flatmap.dll` + `workshop/content/flatmap.json`,
  `deckview/bin/deckview.dll` + `workshop/content/deckview.json`, and
  `playfast/bin/playfast.dll` + `workshop/content/playfast.json` (one Workshop item each)

Copy `docs/images/flat-map.png` (for `flatmap-workshop`), `docs/images/deck-view.png`
(for `deckview-workshop`), or `docs/images/play-fast.png` (for `playfast-workshop`) to the
workspace root as `image.png`. Keep each item's `workshop.json` in
`workshop/<id>-workshop/workshop.json` up to date (title, description, visibility, tags,
changeNote).

Use:

- **Titles:** `One-Page Map — Whole Act on One Screen`, `DeckView — Zoomed-Out Deck Views`, and
  `Play Fast — Strip Dead Pauses & Slow UI Fades`
- **Tags:** `UI`, `Quality of Life`
- **Preview:** workspace-root `image.png` (must stay below the 1 MB uploader limit)
- **Visibility:** `public` for One-Page Map (`3776618284`), DeckView (`3776619975`), and
  Play Fast (`3848440255`)

Upload with:

```text
ModUploader upload -w workshop/flatmap-workshop
ModUploader upload -w workshop/deckview-workshop
ModUploader upload -w workshop/playfast-workshop
```

Remove stale local copies from `<game>/mods/` so Steam Workshop builds are never shadowed:

```powershell
pwsh ./scripts/build.ps1 -CleanLocal
```

## 5. Post-release live verification (mandatory after publishing)

Immediately after publishing, run the standalone live harness (`tests/liveverify/`) against an active run (never blocks packaging/releasing):

```bash
python3 scripts/verify-live.py --use-built   # test exact shipped DLLs immediately before CDN sync
python3 scripts/verify-live.py               # verify Workshop builds with zero stale local shadowing
```

## 6. Updating later

1. Bump `version` in both manifests.
2. For a game update, change `TestedGameVersion` and both `min_game_version` values.
3. Run fast gates (`layouttest`, `check-metadata.py`, `scripts/verify-hooks.sh`, `package.ps1`).
4. Publish the new GitHub Release and Workshop change note, clean local `mods/`, and run `python3 scripts/verify-live.py`.
