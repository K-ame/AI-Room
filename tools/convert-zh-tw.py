#!/usr/bin/env python3
"""Generate the Traditional Chinese UI catalog and README from the Simplified ones.

ADR-0010: zh-TW is not hand-translated. It is produced from zh-CN with the
OpenCC s2twp profile (Taiwan phrases and vocabulary), and the result is
committed so the .NET build needs no Python or OpenCC dependency. Re-run this
script after changing zh-CN/Strings.json or README.zh-CN.md:

    pip install opencc-python-reimplemented
    python tools/convert-zh-tw.py
"""

import json
import sys
from pathlib import Path

try:
    from opencc import OpenCC
except ImportError:
    sys.exit("opencc is required: pip install opencc-python-reimplemented")


def main() -> None:
    root = Path(__file__).resolve().parents[1]
    source = root / "src" / "AIRoom.Shell" / "Localization" / "zh-CN" / "Strings.json"
    target = root / "src" / "AIRoom.Shell" / "Localization" / "zh-TW" / "Strings.json"

    data = json.loads(source.read_text(encoding="utf-8"))
    converter = OpenCC("s2twp")
    converted = {key: converter.convert(value) for key, value in data.items()}

    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(
        json.dumps(converted, ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
        newline="\n",
    )
    print(f"wrote {target.relative_to(root)} ({len(converted)} strings)")

    readme_source = root / "README.zh-CN.md"
    readme_target = root / "README.zh-TW.md"
    if readme_source.exists():
        text = converter.convert(readme_source.read_text(encoding="utf-8"))
        # s2twp leaves a few software terms in Mainland usage; fix the README only
        # (the UI catalog is already generated and reviewed separately).
        for source_term, target_term in {
            "介面卡": "配接器",
            "例項": "執行個體",
            "全域性": "全域",
            "構建": "建置",
            "併發布": "並發布",
            "程序": "行程",
            "復製": "複製",
        }.items():
            text = text.replace(source_term, target_term)
        lines = text.splitlines()
        # Keep each language name in its own script and bold the current one;
        # s2twp would otherwise turn the switcher labels into Traditional.
        for index, line in enumerate(lines):
            if line.startswith("[English](README.md)"):
                lines[index] = (
                    "[English](README.md) | [简体中文](README.zh-CN.md) | **繁體中文** | "
                    "[日本語](README.ja.md) | [한국어](README.ko.md)"
                )
                break
        readme_target.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
        print(f"wrote {readme_target.relative_to(root)} ({len(lines)} lines)")


if __name__ == "__main__":
    main()
