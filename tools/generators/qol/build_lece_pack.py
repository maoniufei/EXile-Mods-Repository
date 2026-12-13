"""Generates mods/qol/client-assets/patches/qol.datpatch.json from mods/qol/content/stacks.json (or client.db)."""

from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from lece_dds import load_jsonc

REPO_ROOT = Path(__file__).resolve().parents[3]
MOD_DIR = REPO_ROOT / "mods" / "qol"
STACKS_JSON = MOD_DIR / "content" / "stacks.json"
OUT_PATCH = MOD_DIR / "client-assets" / "patches" / "qol.datpatch.json"


def main() -> None:
    src = load_jsonc(STACKS_JSON)
    modify: list[dict] = []
    for edit in src.get("edits", []):
        if edit.get("table") != "CurrencyItems":
            continue
        base_id = (
            edit.get("where", {})
            .get("BaseItemTypesKey", {})
            .get("row", {})
            .get("Id")
        )
        if not base_id:
            continue
        fields = {}
        s = edit.get("set", {})
        if "StackSize" in s:
            fields["StackSize"] = s["StackSize"]
        if "CurrencyTab_StackSize" in s:
            fields["CurrencyTab_StackSize"] = s["CurrencyTab_StackSize"]
        if fields:
            modify.append({"id": base_id, "fields": fields})

    doc = {
        "schemaVersion": 1,
        "modId": "qol",
        "tables": {
            "CurrencyItems": {
                "modify": modify,
            }
        },
    }
    OUT_PATCH.parent.mkdir(parents=True, exist_ok=True)
    OUT_PATCH.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(f"Wrote {OUT_PATCH} with {len(modify)} CurrencyItems.modify entries")


if __name__ == "__main__":
    main()
