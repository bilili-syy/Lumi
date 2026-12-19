#!/usr/bin/env python3
"""
Enable or disable the personal-use Douyin Java bridge inside UnityProject/Assets/Plugins/Android/.
Keeps GPL-3.0 upstream protocol code cleanly opt-in and removable in one command.
"""

from __future__ import annotations

import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC_JAVA = ROOT / "AndroidPlugin" / "source-bridge" / "src" / "main" / "java"
DST_DIR = ROOT / "UnityProject" / "Assets" / "Plugins" / "Android" / "douyin-source-bridge"


def main() -> int:
    if len(sys.argv) != 2 or sys.argv[1].lower() not in ("enable", "disable", "status"):
        print("Usage: python tools/sync_personal_douyin_plugin.py [enable|disable|status]")
        return 2

    action = sys.argv[1].lower()
    if action == "status":
        print("Personal Douyin bridge in UnityProject:", "ENABLED" if DST_DIR.exists() else "DISABLED")
        return 0

    if action == "disable":
        if DST_DIR.exists():
            shutil.rmtree(DST_DIR)
            print(f"[DouyinPlugin] Removed {DST_DIR} (restored clean GPL-free offline build).")
        else:
            print("[DouyinPlugin] Already disabled.")
        meta = DST_DIR.with_suffix(".meta")
        if meta.exists():
            meta.unlink()
        return 0

    # enable
    if DST_DIR.exists():
        shutil.rmtree(DST_DIR)
    shutil.copytree(SRC_JAVA, DST_DIR)
    java_count = len(list(DST_DIR.rglob("*.java")))
    print(f"[DouyinPlugin] Synced {java_count} Java files -> {DST_DIR}")
    print("[DouyinPlugin] Reminder: Personal use only (upstream douyin-tv is GPL-3.0). Define ENABLE_PERSONAL_DOUYIN in Unity.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
