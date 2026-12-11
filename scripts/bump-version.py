#!/usr/bin/env python3
"""Bump mod versions and/or target STS2 game version across manifests, code, and docs.

Examples:
  python3 scripts/bump-version.py --bump deckview
  python3 scripts/bump-version.py --game-version 0.116.0 --bump all
  python3 scripts/bump-version.py --set flatmap=0.7.0 --dry-run
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

ALL_MODS = ("flatmap", "deckview", "playfast", "trainmode", "bellbound")
WORKSHOP_CONTENT_MODS = ("flatmap", "deckview", "playfast", "trainmode")
PUBLIC_WORKSHOP_MODS = ("flatmap", "deckview", "playfast")

MOD_CS = {
    "flatmap": ROOT / "flatmap/FlatMapMod.cs",
    "deckview": ROOT / "deckview/DeckViewMod.cs",
    "playfast": ROOT / "playfast/PlayFastMod.cs",
    "trainmode": ROOT / "trainmode/TrainModeMod.cs",
    "bellbound": ROOT / "bellbound/BellboundMod.cs",
}

SEMVER_RE = re.compile(r"^(\d+)\.(\d+)\.(\d+)$")


def validate_semver(value: str, label: str) -> str:
    value = value.strip()
    if not SEMVER_RE.match(value):
        raise SystemExit(f"Invalid semantic version for {label}: '{value}' (expected X.Y.Z)")
    return value


def bump_patch(version: str) -> str:
    match = SEMVER_RE.match(version)
    if not match:
        raise SystemExit(f"Cannot patch-bump non-X.Y.Z version '{version}'")
    major, minor, patch = match.groups()
    return f"{major}.{minor}.{int(patch) + 1}"


def replace_exactly_once(text: str, pattern: str, replacement: str, label: str, flags: int = 0) -> str:
    new_text, count = re.subn(pattern, replacement, text, flags=flags)
    if count == 0:
        raise SystemExit(f"Pattern not found while updating {label}: {pattern}")
    return new_text


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game-version", help="New target STS2 version (e.g. 0.116.0, without 'v')")
    parser.add_argument(
        "--bump",
        nargs="+",
        metavar="MOD",
        default=[],
        help="Patch-bump one or more mods (flatmap deckview playfast trainmode bellbound, or 'all')",
    )
    parser.add_argument(
        "--set",
        action="append",
        default=[],
        metavar="MOD=X.Y.Z",
        help="Set explicit version for a mod (repeatable)",
    )
    parser.add_argument("--dry-run", action="store_true", help="Print planned changes without writing files")
    args = parser.parse_args()

    if not args.game_version and not args.bump and not args.set:
        parser.error("Specify at least one of --game-version, --bump, or --set")

    new_game_ver = validate_semver(args.game_version.lstrip("v"), "--game-version") if args.game_version else None

    explicit_versions: dict[str, str] = {}
    for item in args.set:
        if "=" not in item:
            parser.error(f"Invalid --set argument '{item}' (expected MOD=X.Y.Z)")
        mod_id, ver = item.split("=", 1)
        if mod_id not in ALL_MODS:
            parser.error(f"Unknown mod id '{mod_id}' in --set")
        explicit_versions[mod_id] = validate_semver(ver, f"--set {mod_id}")

    bump_mods: set[str] = set()
    for item in args.bump:
        if item == "all":
            bump_mods.update(ALL_MODS)
        elif item in ALL_MODS:
            bump_mods.add(item)
        else:
            parser.error(f"Unknown mod id '{item}' in --bump")

    pending_writes: list[tuple[Path, bytes, str]] = []
    manifests: dict[str, dict] = {}
    bumped_workshop_mods: list[tuple[str, str]] = []

    for mod_id in ALL_MODS:
        manifest_path = ROOT / mod_id / f"{mod_id}.json"
        raw_text = manifest_path.read_text(encoding="utf-8")
        data = json.loads(raw_text)
        old_ver = validate_semver(data["version"], f"{mod_id}.json version")
        old_game = validate_semver(data["min_game_version"], f"{mod_id}.json min_game_version")

        target_ver = explicit_versions.get(mod_id, bump_patch(old_ver) if mod_id in bump_mods else old_ver)
        target_game = new_game_ver or old_game

        data["version"] = target_ver
        data["min_game_version"] = target_game
        if new_game_ver:
            data["description"] = replace_exactly_once(
                data["description"],
                r"Targets Slay the Spire 2 v\d+\.\d+\.\d+\.",
                f"Targets Slay the Spire 2 v{target_game}.",
                f"{mod_id}/{mod_id}.json description",
            )

        formatted = json.dumps(data, indent=2, ensure_ascii=False) + "\n"
        manifests[mod_id] = data
        if target_ver != old_ver and mod_id in PUBLIC_WORKSHOP_MODS:
            bumped_workshop_mods.append((mod_id, target_ver))

        if formatted != raw_text:
            pending_writes.append((manifest_path, formatted.encode("utf-8"), f"{mod_id}.json ({old_ver}->{target_ver}, sts2 {old_game}->{target_game})"))

        if mod_id in WORKSHOP_CONTENT_MODS:
            ws_content = ROOT / "workshop/content" / f"{mod_id}.json"
            ws_raw = ws_content.read_text(encoding="utf-8") if ws_content.exists() else ""
            if formatted != ws_raw:
                pending_writes.append((ws_content, formatted.encode("utf-8"), f"sync workshop/content/{mod_id}.json"))

    current_game = manifests["flatmap"]["min_game_version"]

    if new_game_ver:
        for mod_id, cs_path in MOD_CS.items():
            cs_text = cs_path.read_text(encoding="utf-8")
            updated_cs = replace_exactly_once(
                cs_text,
                r'(TestedGameVersion\s*=\s*")v\d+\.\d+\.\d+(")',
                rf'\g<1>v{current_game}\2',
                str(cs_path.relative_to(ROOT)),
            )
            if updated_cs != cs_text:
                pending_writes.append((cs_path, updated_cs.encode("utf-8"), f"{cs_path.relative_to(ROOT)} TestedGameVersion -> v{current_game}"))

        lv_path = ROOT / "tests/liveverify/liveverify.json"
        lv_raw = lv_path.read_text(encoding="utf-8")
        lv_data = json.loads(lv_raw)
        lv_data["min_game_version"] = current_game
        lv_formatted = json.dumps(lv_data, indent=2, ensure_ascii=False) + "\n"
        if lv_formatted != lv_raw:
            pending_writes.append((lv_path, lv_formatted.encode("utf-8"), f"liveverify.json -> {current_game}"))

        for mod_id in PUBLIC_WORKSHOP_MODS:
            ws_meta = ROOT / "workshop" / f"{mod_id}-workshop" / "workshop.json"
            raw_bytes = ws_meta.read_bytes()
            has_bom = raw_bytes.startswith(b"\xef\xbb\xbf")
            ws_text = raw_bytes.decode("utf-8-sig")
            updated_ws = replace_exactly_once(
                ws_text,
                r"Built for Slay the Spire 2 v\d+\.\d+\.\d+\.",
                f"Built for Slay the Spire 2 v{current_game}.",
                str(ws_meta.relative_to(ROOT)),
            )
            if updated_ws != ws_text:
                out_bytes = (b"\xef\xbb\xbf" if has_bom else b"") + updated_ws.encode("utf-8")
                pending_writes.append((ws_meta, out_bytes, f"{ws_meta.relative_to(ROOT)} -> v{current_game}"))

        for doc_rel in ("README.md", "DEVELOPMENT.md", "docs/requirements.md"):
            doc_path = ROOT / doc_rel
            doc_text = doc_path.read_text(encoding="utf-8")
            # Target only the compatibility header lines so historical changelog notes stay intact.
            if doc_rel == "DEVELOPMENT.md":
                updated_doc = replace_exactly_once(
                    doc_text,
                    r"(- Current compatibility target: game version \*\*)v\d+\.\d+\.\d+(\*\*)",
                    rf"\g<1>v{current_game}\2",
                    doc_rel,
                )
            elif doc_rel == "README.md":
                updated_doc = replace_exactly_once(
                    doc_text,
                    r"(Slay the Spire 2\*\* \(`)v\d+\.\d+\.\d+(`\))",
                    rf"\g<1>v{current_game}\2",
                    doc_rel,
                )
                updated_doc = replace_exactly_once(
                    updated_doc,
                    r"(Slay the Spire 2 `)v\d+\.\d+\.\d+(`)",
                    rf"\g<1>v{current_game}\2",
                    doc_rel,
                )
            elif doc_rel == "docs/requirements.md":
                updated_doc = replace_exactly_once(
                    doc_text,
                    r"(Slay the Spire 2 \(`)v\d+\.\d+\.\d+(`)",
                    rf"\g<1>v{current_game}\2",
                    doc_rel,
                )
            if updated_doc != doc_text:
                pending_writes.append((doc_path, updated_doc.encode("utf-8"), f"{doc_rel} -> v{current_game}"))

    # Always synchronize PUBLISHING.md mod versions, archive names, and game version
    pub_path = ROOT / "PUBLISHING.md"
    pub_text = pub_path.read_text(encoding="utf-8")
    fm_v = manifests["flatmap"]["version"]
    dv_v = manifests["deckview"]["version"]
    pf_v = manifests["playfast"]["version"]
    tm_v = manifests["trainmode"]["version"]

    updated_pub = replace_exactly_once(
        pub_text,
        r"FlatMap `\d+\.\d+\.\d+`, DeckView `\d+\.\d+\.\d+`, and Play Fast `\d+\.\d+\.\d+` target Slay the Spire 2 `v\d+\.\d+\.\d+`",
        f"FlatMap `{fm_v}`, DeckView `{dv_v}`, and Play Fast `{pf_v}` target Slay the Spire 2 `v{current_game}`",
        "PUBLISHING.md header",
    )
    for mod_id, mdata in manifests.items():
        if mod_id not in WORKSHOP_CONTENT_MODS:
            continue
        updated_pub = replace_exactly_once(
            updated_pub,
            rf"dist/{mod_id}-\d+\.\d+\.\d+-sts2-\d+\.\d+\.\d+\.zip",
            f"dist/{mod_id}-{mdata['version']}-sts2-{current_game}.zip",
            f"PUBLISHING.md archive {mod_id}",
        )
    updated_pub = replace_exactly_once(
        updated_pub,
        r"FlatMap \d+\.\d+\.\d+, DeckView \d+\.\d+\.\d+ & Play Fast \d+\.\d+\.\d+ for STS2 v\d+\.\d+\.\d+",
        f"FlatMap {fm_v}, DeckView {dv_v} & Play Fast {pf_v} for STS2 v{current_game}",
        "PUBLISHING.md release title",
    )
    if updated_pub != pub_text:
        pending_writes.append((pub_path, updated_pub.encode("utf-8"), f"PUBLISHING.md -> FM {fm_v} / DV {dv_v} / PF {pf_v} / TM {tm_v} / v{current_game}"))

    if not pending_writes:
        print("No changes needed.")
        return 0

    for path, content, summary in pending_writes:
        rel = path.relative_to(ROOT)
        if args.dry_run:
            print(f"[dry-run] would update {rel}: {summary}")
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
            print(f"Updated {rel}: {summary}")

    if bumped_workshop_mods:
        print("\nReminder: update changeNote in Workshop metadata before uploading:")
        for mod_id, ver in bumped_workshop_mods:
            print(f"  - workshop/{mod_id}-workshop/workshop.json (version {ver})")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
