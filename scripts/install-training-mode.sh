#!/usr/bin/env bash
# Install only Training Mode in a native Linux Steam install.
set -euo pipefail

fail() { printf 'Training Mode install failed: %s\n' "$*" >&2; exit 1; }

if (( $# > 1 )) || [[ ${1-} == --help ]]; then
    printf 'Usage: %s [path-to-Slay-the-Spire-2]\n' "$0"
    (( $# <= 1 )) || exit 2
    exit 0
fi

game=${1-"$HOME/.local/share/Steam/steamapps/common/Slay the Spire 2"}
[[ -d "$game" ]] || fail "Steam game directory missing: $game. Pass its path as the first argument."
game=$(realpath -e -- "$game")
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
dest="$game/mods/trainmode"

for tool in pwsh dotnet python3 pgrep cmp; do
    command -v "$tool" >/dev/null || fail "Install $tool and rerun this command."
done
if pgrep -x SlayTheSpire2 >/dev/null; then
    fail "Close Slay the Spire 2 before installing."
else
    [[ $? == 1 ]] || fail "Could not check running game processes."
fi

[[ -x "$game/SlayTheSpire2" && -f "$game/SlayTheSpire2" ]] || fail "Missing Linux game executable in $game."
for dll in sts2 GodotSharp 0Harmony; do
    path="$game/data_sts2_linuxbsd_x86_64/$dll.dll"
    [[ -r "$path" && -s "$path" ]] || fail "Missing or unreadable $path. Verify the game files in Steam."
done

python3 - "$game" <<'PY'
import json
import os
import re
import sys
from pathlib import Path

game = Path(sys.argv[1])
try:
    installed = json.loads((game / "release_info.json").read_text(encoding="utf-8"))["version"]
    manifest = json.loads(Path("trainmode/trainmode.json").read_text(encoding="utf-8"))
    target = "v" + manifest["min_game_version"]
    source = Path("trainmode/TrainModeMod.cs").read_text(encoding="utf-8")
except (OSError, ValueError, TypeError, KeyError) as error:
    sys.exit(f"Cannot verify the game or mod version: {error}")
if manifest.get("id") != "trainmode" or not manifest.get("version"):
    sys.exit("Invalid Training Mode manifest. Check trainmode/trainmode.json.")
if re.findall(r'\bTestedGameVersion\s*=\s*"([^"]+)"', source) != [target]:
    sys.exit("Training Mode source and manifest disagree on the tested game version.")
if installed != target:
    sys.exit(f"Game is {installed}. Use a Training Mode build verified for that version (this one targets {target}).")

# build.ps1 overwrites both files. Check both before either one changes.
dest = game / "mods" / "trainmode"
for path in (dest.parent, dest, dest / "trainmode.dll", dest / "trainmode.json"):
    if path.is_symlink():
        sys.exit(f"Refusing to install through a symbolic link: {path}")
    if not path.exists():
        if not path.parent.exists():
            continue
        path = path.parent
    elif path.parent == dest:
        if not path.is_file() or path.stat().st_nlink != 1:
            sys.exit(f"Expected a regular, unshared file at {path}")
    elif not path.is_dir():
        sys.exit(f"Expected a directory at {path}")
    if not os.access(path, os.W_OK):
        sys.exit(f"Read-only or unwritable destination: {path}. Run from a session with write access to the game.")
print(f"Installing Training Mode {manifest['version']} for Slay the Spire 2 {installed}")
PY

STS2="$game" pwsh -NoProfile -File ./scripts/build.ps1 -Only trainmode -Install -Public
for source in trainmode/bin/trainmode.dll trainmode/trainmode.json; do
    cmp -- "$source" "$dest/${source##*/}" || fail "Installed ${source##*/} does not match $source. Reinstall before playing."
done
printf 'Verified both Training Mode files in %s\n' "$dest"
