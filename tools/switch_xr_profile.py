#!/usr/bin/env python3
"""Switch isolated Unity Package manifests (editor | quest | pico) to prevent vendor SDK conflicts."""

from __future__ import annotations

import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PKG_DIR = ROOT / "UnityProject" / "Packages"
PLUGIN_DIR = ROOT / "UnityProject" / "Assets" / "Plugins" / "Android"

PROFILES = {
    "editor": (PKG_DIR / "manifest.editor.json", None),
    "quest": (PKG_DIR / "manifest.quest.json", PLUGIN_DIR / "AndroidManifest.quest.xml"),
    "pico": (PKG_DIR / "manifest.pico.json", PLUGIN_DIR / "AndroidManifest.pico.xml"),
}


def main() -> int:
    if len(sys.argv) != 2 or sys.argv[1].lower() not in PROFILES:
        print("Usage: python tools/switch_xr_profile.py [editor|quest|pico]")
        return 2

    profile = sys.argv[1].lower()
    src_manifest, src_android_manifest = PROFILES[profile]
    dst_manifest = PKG_DIR / "manifest.json"
    dst_android_manifest = PLUGIN_DIR / "AndroidManifest.xml"

    shutil.copy2(src_manifest, dst_manifest)
    print(f"[XR Profile] Copied {src_manifest.name} -> manifest.json")

    if src_android_manifest is not None and src_android_manifest.exists():
        shutil.copy2(src_android_manifest, dst_android_manifest)
        print(f"[XR Profile] Copied {src_android_manifest.name} -> AndroidManifest.xml")
    elif dst_android_manifest.exists():
        dst_android_manifest.unlink()
        print("[XR Profile] Removed platform-specific AndroidManifest.xml for editor profile")

    # Prevent stale null OpenXRFeature references when switching between Meta and PICO packages
    oxr_settings = ROOT / "UnityProject" / "Assets" / "XR" / "Settings" / "OpenXR Package Settings.asset"
    for p in (oxr_settings, oxr_settings.with_suffix(".asset.meta")):
        if p.exists():
            p.unlink()
            print(f"[XR Profile] Cleared stale {p.name} for clean vendor OpenXR regeneration")

    print(f"[XR Profile] Active profile: {profile}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
