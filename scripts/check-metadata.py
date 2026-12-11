#!/usr/bin/env python3
"""Public-CI checks that do not require proprietary STS2 assemblies.

The repo ships FOUR independent mods: FlatMap (map view, flatmap/), DeckView
(deck zoom, deckview/), Play Fast (pacing, playfast/), and Training Mode
(staging, what-if simulator, and map predictor, trainmode/). Each has a root
manifest, a synchronized Workshop manifest, and a TestedGameVersion constant
that must agree with min_game_version.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

MODS = (
    {
        "id": "flatmap",
        "name": "FlatMap",
        "manifest": "flatmap/flatmap.json",
        "source": "flatmap/FlatMapMod.cs",
    },
    {
        "id": "deckview",
        "name": "DeckView",
        "manifest": "deckview/deckview.json",
        "source": "deckview/DeckViewMod.cs",
    },
    {
        "id": "playfast",
        "name": "PlayFast",
        "manifest": "playfast/playfast.json",
        "source": "playfast/PlayFastMod.cs",
    },
    {
        "id": "trainmode",
        "name": "TrainingMode",
        "manifest": "trainmode/trainmode.json",
        "source": "trainmode/TrainModeMod.cs",
    },
)


def fail(message: str) -> None:
    print(f"metadata check failed: {message}", file=sys.stderr)
    raise SystemExit(1)


manifests: dict[str, dict] = {}
for mod in MODS:
    root_manifest = json.loads((ROOT / mod["manifest"]).read_text(encoding="utf-8"))
    workshop_path = ROOT / "workshop/content" / f"{mod['id']}.json"
    workshop_manifest = json.loads(workshop_path.read_text(encoding="utf-8"))
    if root_manifest != workshop_manifest:
        fail(f"{mod['manifest']} and workshop/content/{mod['id']}.json differ")
    if root_manifest.get("id") != mod["id"]:
        fail(f"{mod['manifest']} id is not '{mod['id']}'")
    manifests[mod["id"]] = root_manifest

    source = (ROOT / mod["source"]).read_text(encoding="utf-8")
    match = re.search(r'TestedGameVersion\s*=\s*"v([^"]+)"', source)
    if not match:
        fail(f"could not find TestedGameVersion in {mod['source']}")
    if match.group(1) != root_manifest["min_game_version"]:
        fail(f"{mod['name']}: TestedGameVersion and min_game_version differ")

    if root_manifest.get("affects_gameplay") is not False:
        fail(f"{mod['name']} must remain marked visibility-only")
    description = root_manifest.get("description", "").lower()
    for phrase in ("slay the spire 2", "does not change", "gameplay"):
        if phrase not in description:
            fail(f"{mod['name']} manifest description is missing '{phrase}'")

versions = {m["min_game_version"] for m in manifests.values()}
if len(versions) != 1:
    fail(f"mods target different game versions: {sorted(versions)}")

for relative in ("README.md", "DEVELOPMENT.md", "PUBLISHING.md", "docs/requirements.md"):
    text = (ROOT / relative).read_text(encoding="utf-8")
    # "work or crash" is intentionally NOT flagged: DEVELOPMENT.md legitimately documents the
    # strict dev-build failure mode (PUBLIC_BUILD controls the public revert-with-warning).
    for stale in ("v0.108.0", "ToggleOffset", "MiniMapView"):
        if stale.lower() in text.lower():
            fail(f"{relative} contains stale text '{stale}'")

game_version = manifests["flatmap"]["min_game_version"]

# Local-only experimental mod check: target game version must match, and it must never enter
# workshop/ or dist/.
bb_manifest = json.loads((ROOT / "bellbound/bellbound.json").read_text(encoding="utf-8"))
if bb_manifest.get("id") != "bellbound":
    fail("bellbound/bellbound.json id is not 'bellbound'")
bb_source = (ROOT / "bellbound/BellboundMod.cs").read_text(encoding="utf-8")
bb_match = re.search(r'TestedGameVersion\s*=\s*"v([^"]+)"', bb_source)
if not bb_match:
    fail("could not find TestedGameVersion in bellbound/BellboundMod.cs")
if bb_match.group(1) != bb_manifest["min_game_version"]:
    fail("Bellbound: TestedGameVersion and min_game_version differ")
if bb_manifest["min_game_version"] != game_version:
    fail(f"Bellbound min_game_version {bb_manifest['min_game_version']} != {game_version}")

for relative in ("README.md", "DEVELOPMENT.md", "PUBLISHING.md"):
    text = (ROOT / relative).read_text(encoding="utf-8")
    if f"v{game_version}" not in text:
        fail(f"{relative} does not mention current STS2 v{game_version}")

publishing = (ROOT / "PUBLISHING.md").read_text(encoding="utf-8")
for mod_id, manifest in manifests.items():
    expected_archive = f"{mod_id}-{manifest['version']}-sts2-{game_version}.zip"
    if expected_archive not in publishing:
        fail(f"PUBLISHING.md does not name current archive {expected_archive}")

for relative in ("docs/images/deck-view.png", "docs/images/flat-map.png", "docs/images/play-fast.png"):
    size = (ROOT / relative).stat().st_size
    if size >= 1_000_000:
        fail(f"{relative} is {size} bytes; Workshop preview must be below 1 MB")

if not (ROOT / "LICENSE").is_file():
    fail("LICENSE is missing")
map_source = (ROOT / "flatmap/FlatMapMod.cs").read_text(encoding="utf-8")
if "DumpMinimapGraph = true" in map_source:
    fail("production map dumps are enabled")

for forbidden_dir in (ROOT / "workshop", ROOT / "dist"):
    if forbidden_dir.is_dir():
        for pattern in ("*liveverify*", "*bellbound*"):
            for match in forbidden_dir.rglob(pattern):
                fail(f"local-only artifact '{match}' must never be packaged/uploaded")

print(
    "metadata OK: "
    + " / ".join(f"{m['name']} {manifests[m['id']]['version']}" for m in MODS)
    + f" / Bellbound {bb_manifest['version']} (local-only) / STS2 {game_version}"
)
