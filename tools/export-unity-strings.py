#!/usr/bin/env python3
"""Copy the shell UI catalogs into the Unity player's Resources folder (ADR-0010).

The player is a separate process and cannot read the shell's embedded resources, so
it ships its own copies of the same five catalogs. This script is the only writer;
X-I18N-02 in the .NET test suite fails when the copies drift. Re-run it after any
change to src/AIRoom.Shell/Localization/*/Strings.json:

    python tools/export-unity-strings.py
"""

import json
import sys
from pathlib import Path

LANGUAGES = ["en", "zh-CN", "zh-TW", "ja", "ko"]


def main() -> None:
    root = Path(__file__).resolve().parents[1]
    source_root = root / "src" / "AIRoom.Shell" / "Localization"
    target_root = root / "unity" / "AIRoom.Unity" / "Assets" / "AIRoom.Unity.Runtime" / "Resources" / "AIRoomStrings"

    catalogs = {}
    for language in LANGUAGES:
        path = source_root / language / "Strings.json"
        catalogs[language] = json.loads(path.read_text(encoding="utf-8"))

    reference = set(catalogs["en"])
    for language in LANGUAGES:
        keys = set(catalogs[language])
        if keys != reference:
            missing = sorted(reference - keys)
            extra = sorted(keys - reference)
            sys.exit(f"{language}: missing={missing} extra={extra}")

    target_root.mkdir(parents=True, exist_ok=True)
    for language in LANGUAGES:
        target = target_root / f"{language}.json"
        target.write_text(
            json.dumps(catalogs[language], ensure_ascii=False, indent=2) + "\n",
            encoding="utf-8",
            newline="\n",
        )
        print(f"wrote {target.relative_to(root)} ({len(catalogs[language])} strings)")


if __name__ == "__main__":
    main()
