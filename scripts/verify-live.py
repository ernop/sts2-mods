#!/usr/bin/env python3
"""Run post-release live verification in Slay the Spire 2 using the temporary dev-only
tests/liveverify harness against unmodified shipped mods.

Usage:
  python3 scripts/verify-live.py               # Verify Workshop (or currently installed) builds
  python3 scripts/verify-live.py --use-built   # Temporarily stage <id>/bin/<id>.dll during run
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WORKSHOP_MOD_IDS = ("flatmap", "deckview", "playfast")
ALL_MOD_IDS = ("flatmap", "deckview", "playfast", "trainmode")
MOD_IDS = ALL_MOD_IDS
STALE_LOCAL_MSG = "Disabling the Steam workshop version"


def find_game_dir(override: str | None) -> Path:
    candidates = []
    if override:
        candidates.append(Path(override))
    if env := os.environ.get("STS2"):
        candidates.append(Path(env))
    candidates.append(Path.home() / ".local/share/Steam/steamapps/common/Slay the Spire 2")
    for p in candidates:
        if (p / "SlayTheSpire2").is_file():
            return p
    raise SystemExit(f"Could not locate SlayTheSpire2 in {[str(c) for c in candidates]}")


def find_saves_dir_and_settings() -> tuple[Path | None, Path | None]:
    steam_dir = Path.home() / ".local/share/SlayTheSpire2/steam"
    if not steam_dir.is_dir():
        return None, None
    saves = sorted(steam_dir.glob("*/modded/profile1/saves"))
    if not saves:
        saves = sorted(steam_dir.glob("*/profile1/saves"))
    settings = sorted(steam_dir.glob("*/settings.save"))
    return (saves[0] if saves else None, settings[0] if settings else None)


def sha256_file(path: Path | None) -> str | None:
    if path is None or not path.is_file():
        return None
    return hashlib.sha256(path.read_bytes()).hexdigest()


def dir_entries(path: Path | None) -> set[str] | None:
    if path is None or not path.is_dir():
        return None
    return {p.name for p in path.iterdir()}


def strip_liveverify_from_settings(settings_path: Path | None) -> None:
    if settings_path is None or not settings_path.is_file():
        return
    try:
        data = json.loads(settings_path.read_text(encoding="utf-8"))
    except Exception:
        return
    mod_settings = data.get("mod_settings")
    if not isinstance(mod_settings, dict):
        return
    mod_list = mod_settings.get("mod_list")
    if not isinstance(mod_list, list):
        return
    filtered = [m for m in mod_list if not (isinstance(m, dict) and m.get("id") == "liveverify")]
    if len(filtered) != len(mod_list):
        mod_settings["mod_list"] = filtered
        settings_path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sts2", help="Override Slay the Spire 2 install directory")
    parser.add_argument(
        "--use-built",
        action="store_true",
        help="Temporarily install <id>/bin/<id>.dll during verification (cleans up on exit)",
    )
    parser.add_argument(
        "--bellbound",
        action="store_true",
        help="Run live character/card/combat checks against installed bellbound mod",
    )
    parser.add_argument("--timeout", type=int, default=150, help="Game timeout in seconds")
    parser.add_argument(
        "--screenshots",
        help="Optional directory where LiveVerifyContext saves debug screenshots during live checks",
    )
    parser.add_argument(
        "--showcase-save",
        help="Optional .save path for read-only real-run showcase screenshot capture",
    )
    parser.add_argument(
        "--showcase-mode",
        choices=("run", "shop"),
        default="run",
        help="Showcase capture flow ('run' or 'shop')",
    )
    parser.add_argument(
        "--showcase-store",
        help="Optional trainmode_store dir copied into a temp folder for read-only showcase capture",
    )
    args = parser.parse_args()

    # Check if STS2 is already running
    pgrep = subprocess.run(["pgrep", "-x", "SlayTheSpire2"], capture_output=True, text=True)
    if pgrep.returncode == 0 and pgrep.stdout.strip():
        print("SlayTheSpire2 is already running; close it before running verify-live.py.", file=sys.stderr)
        return 2

    game_dir = find_game_dir(args.sts2)
    sts2_data = game_dir / "data_sts2_linuxbsd_x86_64"
    mods_root = game_dir / "mods"
    user_dir = Path.home() / ".local/share/SlayTheSpire2"
    godot_log = user_dir / "logs/godot.log"
    saves_dir, settings_path = find_saves_dir_and_settings()

    tracked_files = (
        ("current_run.save", saves_dir / "current_run.save" if saves_dir else None),
        ("progress.save", saves_dir / "progress.save" if saves_dir else None),
        ("prefs.save", saves_dir / "prefs.save" if saves_dir else None),
    )
    file_hashes_before = {name: sha256_file(path) for name, path in tracked_files}
    tracked_dirs = (
        ("history", saves_dir / "history" if saves_dir else None),
        ("runitback", saves_dir / "runitback" if saves_dir else None),
    )
    dir_entries_before = {name: dir_entries(path) for name, path in tracked_dirs}

    cfg_backups: dict[Path, bytes | None] = {}
    for mod_id in MOD_IDS:
        cfg = user_dir / f"{mod_id}.cfg"
        cfg_backups[cfg] = cfg.read_bytes() if cfg.is_file() else None

    # Build liveverify harness
    liveverify_csproj = ROOT / "tests/liveverify/liveverify.csproj"
    liveverify_out = ROOT / "tests/liveverify/bin"
    print("Building LiveVerify test harness...")
    build = subprocess.run(
        [
            "dotnet",
            "build",
            str(liveverify_csproj),
            "-c",
            "Release",
            f"-p:Sts2Data={sts2_data}",
            "-o",
            str(liveverify_out),
        ],
        text=True,
    )
    if build.returncode != 0:
        return build.returncode

    mods_root.mkdir(parents=True, exist_ok=True)
    liveverify_dest = mods_root / "liveverify"
    temp_mod_dirs: list[Path] = []
    tmp_showcase_store: Path | None = None
    proc: subprocess.Popen[bytes] | None = None
    old_log_bytes = godot_log.read_bytes() if godot_log.is_file() else b""

    proc_rc: int | None = None
    std_output_text = ""
    tmp_std = tempfile.TemporaryFile(mode="w+b")

    try:
        # Install temporary liveverify harness
        liveverify_dest.mkdir(parents=True, exist_ok=True)
        shutil.copy2(liveverify_out / "liveverify.dll", liveverify_dest / "liveverify.dll")
        shutil.copy2(ROOT / "tests/liveverify/liveverify.json", liveverify_dest / "liveverify.json")

        if args.showcase_save:
            save_path = Path(args.showcase_save).expanduser().resolve()
            if not save_path.is_file():
                raise SystemExit(f"Showcase save not found: {save_path}")
            if args.showcase_store:
                src_store = Path(args.showcase_store).expanduser().resolve()
                if not src_store.is_dir():
                    raise SystemExit(f"Showcase store not found: {src_store}")
                tmp_showcase_store = Path(tempfile.mkdtemp(prefix="trainmode_showcase_store_"))
                shutil.copytree(src_store, tmp_showcase_store, dirs_exist_ok=True)
            shot_out = (
                Path(args.screenshots).expanduser().resolve()
                if args.screenshots
                else Path(tempfile.mkdtemp(prefix="trainmode_showcase_shots_"))
            )
            shot_out.mkdir(parents=True, exist_ok=True)
            showcase_cfg = {
                "savePath": str(save_path),
                "mode": args.showcase_mode,
                "storeDir": str(tmp_showcase_store) if tmp_showcase_store is not None else "",
                "outputDir": str(shot_out),
            }
            (liveverify_dest / "liveverify_showcase.json").write_text(
                json.dumps(showcase_cfg, indent=2) + "\n", encoding="utf-8"
            )

        # Optionally stage freshly built public/local DLLs for immediate post-upload verification
        if args.use_built:
            for mod_id in MOD_IDS:
                dll = ROOT / mod_id / "bin" / f"{mod_id}.dll"
                manifest = ROOT / mod_id / f"{mod_id}.json"
                if not dll.is_file():
                    raise SystemExit(f"Missing built DLL {dll}; run pwsh ./scripts/build.ps1 first")
                dest = mods_root / mod_id
                if dest.exists():
                    raise SystemExit(
                        f"Local copy {dest} already exists; clean it with pwsh ./scripts/build.ps1 -CleanLocal first"
                    )
                dest.mkdir(parents=True, exist_ok=True)
                temp_mod_dirs.append(dest)
                shutil.copy2(dll, dest / f"{mod_id}.dll")
                shutil.copy2(manifest, dest / f"{mod_id}.json")

        env = os.environ.copy()
        env.setdefault("DISPLAY", ":0")
        env["SteamAppId"] = "2868840"
        env["SteamGameId"] = "2868840"
        if args.bellbound:
            env["LIVEVERIFY_BELLBOUND"] = "1"
        if args.screenshots:
            shot_dir = Path(args.screenshots).expanduser().resolve()
            shot_dir.mkdir(parents=True, exist_ok=True)
            env["LIVEVERIFY_SCREENSHOT_DIR"] = str(shot_dir)

        print("Launching Slay the Spire 2 for LiveVerify...")
        proc = subprocess.Popen(
            [str(game_dir / "SlayTheSpire2"), "--rendering-driver", "vulkan"],
            cwd=str(game_dir),
            env=env,
            stdout=tmp_std,
            stderr=subprocess.STDOUT,
        )

        timed_out = False
        try:
            proc_rc = proc.wait(timeout=args.timeout)
        except subprocess.TimeoutExpired:
            timed_out = True
            proc.send_signal(signal.SIGTERM)
            try:
                proc_rc = proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc_rc = proc.wait(timeout=5)

    finally:
        try:
            tmp_std.seek(0)
            std_output_text = tmp_std.read().decode("utf-8", errors="replace")
        finally:
            tmp_std.close()

        # Clean up liveverify, temporary staged mods, and temporary showcase store
        if liveverify_dest.exists():
            shutil.rmtree(liveverify_dest, ignore_errors=True)
        for td in temp_mod_dirs:
            if td.exists():
                shutil.rmtree(td, ignore_errors=True)
        if tmp_showcase_store is not None and tmp_showcase_store.exists():
            shutil.rmtree(tmp_showcase_store, ignore_errors=True)

        # Restore cfg files verbatim
        for cfg, content in cfg_backups.items():
            if content is None:
                cfg.unlink(missing_ok=True)
            else:
                cfg.write_bytes(content)

        # Remove liveverify residue from settings.save if STS2 recorded it
        strip_liveverify_from_settings(settings_path)

    # Read log delta only if Godot literally appended to the exact previous file without truncating/rotating.
    if not godot_log.is_file():
        print(f"ERROR: godot.log missing at {godot_log}", file=sys.stderr)
        return 1
    log_bytes = godot_log.read_bytes()
    if old_log_bytes and len(log_bytes) >= len(old_log_bytes) and log_bytes[:len(old_log_bytes)] == old_log_bytes:
        log_bytes = log_bytes[len(old_log_bytes):]
    log_text = log_bytes.decode("utf-8", errors="replace")

    print("\n=== LiveVerify log summary ===")
    for line in log_text.splitlines():
        if any(tag in line for tag in ("[FlatMap]", "[DeckView]", "[PlayFast]", "[TrainingMode]", "[Bellbound]", "[LiveVerify]", "DISABLED", STALE_LOCAL_MSG)):
            print(line)

    failures: list[str] = []
    if timed_out:
        failures.append(f"Game timed out after {args.timeout}s")
    if proc_rc not in (0, None):
        failures.append(f"Game exited with non-zero code {proc_rc}")

    expected_loaded = ["[Bellbound] Initialized"] if args.bellbound else ["[FlatMap] loaded", "[DeckView] loaded", "[PlayFast] loaded"]
    if args.use_built and not args.bellbound:
        expected_loaded.append("[TrainingMode] loaded")

    for tag in expected_loaded:
        if tag not in log_text:
            failures.append(f"Missing log line: {tag}")

    if "[LiveVerify] ALL_CHECKS_PASSED" not in log_text:
        failures.append("Missing [LiveVerify] ALL_CHECKS_PASSED")
    if args.bellbound:
        if "[LiveVerify] Bellbound checks passed" not in log_text:
            failures.append("Missing [LiveVerify] Bellbound checks passed")
    elif args.showcase_save:
        if "[LiveVerify] SHOWCASE_PASSED" not in log_text:
            failures.append("Missing [LiveVerify] SHOWCASE_PASSED")
    elif args.use_built and "[LiveVerify] TrainingMode checks passed" not in log_text:
        failures.append("Missing [LiveVerify] TrainingMode checks passed")

    for line in log_text.splitlines():
        if "[LiveVerify] FAIL" in line or "DISABLED —" in line:
            failures.append(f"Error in log: {line.strip()}")
        if args.bellbound and (
            "LocException" in line
            or ("[Bellbound]" in line and "ERROR" in line)
            or ("Model was accessed before it was set" in line)
            or ("cannot find sfx path: event:/sfx/characters/bellbound" in line)
            or ("KeyNotFoundException" in line)
        ):
            failures.append(f"Bellbound runtime error in log: {line.strip()}")
        if "is not the tested" in line:
            failures.append(f"TestedGameVersion mismatch: {line.strip()}")
        if not args.use_built and not args.bellbound and STALE_LOCAL_MSG in line:
            failures.append(f"Stale local mod shadowing Workshop: {line.strip()}")

    for name, path in tracked_files:
        after = sha256_file(path)
        if file_hashes_before[name] != after:
            failures.append(f"{name} modified during test ({path})")

    for name, path in tracked_dirs:
        after_entries = dir_entries(path)
        if dir_entries_before[name] != after_entries:
            failures.append(f"{name}/ modified during test ({path})")

    # Verify manifest versions match repo when testing Workshop/installed builds
    if not args.use_built:
        ws_root = Path.home() / ".local/share/Steam/steamapps/workshop/content/2868840"
        ws_ids = {"flatmap": "3776618284", "deckview": "3776619975", "playfast": "3848440255"}
        for mod_id, wid in ws_ids.items():
            repo_ver = json.loads((ROOT / mod_id / f"{mod_id}.json").read_text())["version"]
            ws_manifest = ws_root / wid / f"{mod_id}.json"
            if ws_manifest.is_file():
                ws_ver = json.loads(ws_manifest.read_text())["version"]
                if ws_ver != repo_ver:
                    print(f"NOTE: Steam Workshop {mod_id} local cache is {ws_ver} (repo is {repo_ver}; Steam CDN may still be syncing)")

    print()
    if proc_rc not in (0, None) or failures:
        if std_output_text.strip():
            tail_lines = std_output_text.splitlines()[-60:]
            print("\n=== Captured process stdout/stderr (last 60 lines) ===", file=sys.stderr)
            for l in tail_lines:
                print(l, file=sys.stderr)
        print(f"\nProcess exit code: {proc_rc}", file=sys.stderr)

    if failures:
        print("LIVE VERIFICATION FAILED:", file=sys.stderr)
        for f in failures:
            print(f"  - {f}", file=sys.stderr)
        return 1

    print("LIVE VERIFICATION PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
