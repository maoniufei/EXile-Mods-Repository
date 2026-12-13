"""Generates excitingitems LECE client-assets, Client/stat_descriptions_append.txt, and data/lece-server-overlays.json
from mods/excitingitems/content/*.json + stock LOCAL EXILE/data/client.db."""

from __future__ import annotations

import json
import sqlite3
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from lece_dds import build_poe_dds_pair_from_png_base64, load_jsonc, write_utf16le_bom_crlf

REPO_ROOT = Path(__file__).resolve().parents[3]
STOCK_CLIENT_DB = REPO_ROOT.parent / "LOCAL EXILE" / "data" / "client.db"
MOD_DIR = REPO_ROOT / "mods" / "excitingitems"
CONTENT_DIR = MOD_DIR / "content"
CLIENT_ASSETS = MOD_DIR / "client-assets"
CLIENT_PROJ_DIR = MOD_DIR / "Client"
DATA_DIR = MOD_DIR / "data"

ORB_PACKS = [
    "craftorbs.json",
    "defiledorb.json",
    "krangleorb.json",
    "limitbreakorb.json",
    "radiantorb.json",
]
MOD_PACKS = [
    "marker.json",
    "legacymarker.json",
    "pendulum.json",
    "customimplicits.json",
    "twistedmods.json",
]
EDIT_PACKS = [
    "recombinators.json",
    "reflectingmist.json",
    "legacycurrency.json",
]

CURRENCY_IT_BODY = 'version 3\nextends "Metadata/Items/Currency/StackableCurrency"\n'


def slug_key(prefix: str, raw: str) -> str:
    cleaned = "".join(ch if ch.isalnum() else "_" for ch in raw).strip("_").lower()
    while "__" in cleaned:
        cleaned = cleaned.replace("__", "_")
    return f"{prefix}_{cleaned}"


def main() -> None:
    if not STOCK_CLIENT_DB.exists():
        raise FileNotFoundError(f"Stock client.db not found at {STOCK_CLIENT_DB}")

    db = sqlite3.connect(STOCK_CLIENT_DB)
    if db.execute("SELECT COUNT(*) FROM BaseItemTypes WHERE Id LIKE '%LocalExile%'").fetchone()[0] != 0:
        raise RuntimeError(f"Expected unpatched stock client.db at {STOCK_CLIENT_DB}, found LocalExile rows.")

    stats_by_id = {row[1]: row[0] for row in db.execute("SELECT _row, Id FROM Stats")}
    currency_copy_by_base_id = {
        row[0]: (row[1], row[2], row[3])
        for row in db.execute(
            """
            SELECT b.Id, b.ModDomain, c.Action, b.SoundEffect
            FROM CurrencyItems c
            JOIN BaseItemTypes b ON c.BaseItemTypesKey = b._row
            """
        )
    }

    # --- 1. Orbs: icons (.dds + .dds.header), .it files, ItemVisualIdentity, BaseItemTypes, CurrencyItems ---
    visual_key_by_id: dict[str, str] = {}
    base_key_by_id: dict[str, str] = {}
    visual_appends: list[dict] = []
    base_appends: list[dict] = []
    currency_appends: list[dict] = []
    orb_overlays: list[dict] = []

    dds_path_map: dict[str, str] = {}
    written_icons = 0
    written_its = 0

    for pack_name in ORB_PACKS:
        pack = load_jsonc(CONTENT_DIR / pack_name)
        for f in pack.get("files", []):
            if "imageBase64" not in f:
                continue
            old_dds = f["path"]
            filename = Path(old_dds).name
            new_dds = f"Art/2DItems/Currency/Mods/excitingitems/{filename}"
            dds_path_map[old_dds] = new_dds

            dds_bytes, hdr_bytes = build_poe_dds_pair_from_png_base64(f["imageBase64"])
            out_dds = CLIENT_ASSETS / Path(*new_dds.split("/"))
            out_hdr = CLIENT_ASSETS / Path(*(new_dds + ".header").split("/"))
            out_dds.parent.mkdir(parents=True, exist_ok=True)
            out_dds.write_bytes(dds_bytes)
            out_hdr.write_bytes(hdr_bytes)
            written_icons += 1

        base_meta: dict[str, dict] = {}
        visual_meta: dict[str, dict] = {}

        for row in pack.get("rows", []):
            table = row["table"]
            if table == "StashTabAffinityByBaseItemType":
                continue

            if table == "ItemVisualIdentity":
                clone_id = row["copyOf"]["Id"]
                s = row["set"]
                vid = s["Id"]
                vkey = slug_key("vis", vid)
                visual_key_by_id[vid] = vkey
                new_dds = dds_path_map[s["DDSFile"]]
                fields = dict(s)
                fields["DDSFile"] = new_dds
                for clear_col in (
                    "Pickup_AchievementItemsKeys",
                    "Identify_AchievementItemsKeys",
                    "Corrupt_AchievementItemsKeys",
                    "KalandraAchievement",
                    "HeistAchievement",
                ):
                    fields.setdefault(clear_col, [])
                visual_appends.append({"key": vkey, "cloneFromId": clone_id, "fields": fields})
                visual_meta[vid] = {"key": vkey, "id": vid, "ddsFile": new_dds}

            elif table == "BaseItemTypes":
                clone_id = row["copyOf"]["Id"]
                s = row["set"]
                bid = s["Id"]
                bkey = slug_key("base", bid.rsplit("/", 1)[-1])
                base_key_by_id[bid] = bkey
                ref_vid = s["ItemVisualIdentity"]["row"]["Id"]
                vkey = visual_key_by_id[ref_vid]

                fields = dict(s)
                fields["ItemVisualIdentity"] = f"$ref:ItemVisualIdentity:{vkey}"
                base_appends.append({"key": bkey, "cloneFromId": clone_id, "fields": fields})

                it_rel = bid + ".it"
                it_path = CLIENT_ASSETS / Path(*it_rel.split("/"))
                write_utf16le_bom_crlf(it_path, CURRENCY_IT_BODY)
                written_its += 1

                base_meta[bid] = {
                    "key": bkey,
                    "id": bid,
                    "name": s["Name"],
                    "dropLevel": s.get("DropLevel", 1),
                    "cloneFromId": clone_id,
                    "visualId": ref_vid,
                    "visualKey": vkey,
                }

            elif table == "CurrencyItems":
                clone_base_id = row["copyOf"]["BaseItemTypesKey"]["row"]["Id"]
                s = row["set"]
                ref_bid = s["BaseItemTypesKey"]["row"]["Id"]
                bkey = base_key_by_id[ref_bid]
                ckey = slug_key("cur", ref_bid.rsplit("/", 1)[-1])

                fields = dict(s)
                fields["BaseItemTypesKey"] = f"$ref:BaseItemTypes:{bkey}"
                currency_appends.append({"key": ckey, "cloneFromId": clone_base_id, "fields": fields})

                meta = base_meta[ref_bid]
                _, template_action, _ = currency_copy_by_base_id[clone_base_id]
                orb_overlays.append(
                    {
                        "id": meta["id"],
                        "name": meta["name"],
                        "baseKey": meta["key"],
                        "visualId": meta["visualId"],
                        "visualKey": meta["visualKey"],
                        "templateId": clone_base_id,
                        "dropLevel": meta["dropLevel"],
                        "maxStack": int(s.get("StackSize", 20)),
                        "currencyAction": template_action or "",
                    }
                )

    # --- 2. CurrencyItems edits (recombinators, reflecting mist, horizon/harbinger) ---
    currency_modifies: list[dict] = []
    currency_action_overrides: list[dict] = []
    for pack_name in EDIT_PACKS:
        pack = load_jsonc(CONTENT_DIR / pack_name)
        for edit in pack.get("edits", []):
            if edit["table"] != "CurrencyItems":
                continue
            target_id = edit["where"]["BaseItemTypesKey"]["row"]["Id"]
            fields = {}
            for k, v in edit["set"].items():
                if k == "__col22":
                    fields[k] = bool(v)
                else:
                    fields[k] = v
            currency_modifies.append({"id": target_id, "fields": fields})
            if "Action" in fields:
                currency_action_overrides.append({"id": target_id, "action": fields["Action"]})

    # --- 3. ModType, BuffDefinitions, Mods, stat_descriptions append lines ---
    modtype_key_by_name: dict[str, str] = {}
    modtype_appends: list[dict] = []
    buff_appends: list[dict] = []
    mod_appends: list[dict] = []

    buff_overlays: list[dict] = []
    mod_overlays: list[dict] = []
    stat_desc_lines: list[str] = []

    def convert_value(val):
        if isinstance(val, dict) and "row" in val:
            ref = val["row"]
            rt = ref["table"]
            if rt == "Stats":
                sid = ref["Id"]
                if sid not in stats_by_id:
                    raise KeyError(f"Unknown Stats.Id '{sid}'")
                return stats_by_id[sid]
            if rt == "ModType":
                mname = ref["Name"]
                return f"$ref:ModType:{modtype_key_by_name[mname]}"
            raise ValueError(f"Unsupported symbolic row ref: {ref}")
        if isinstance(val, list):
            return [convert_value(x) for x in val]
        return val

    for pack_name in MOD_PACKS:
        pack = load_jsonc(CONTENT_DIR / pack_name)
        for f in pack.get("files", []):
            if f.get("path") == "Metadata/StatDescriptions/stat_descriptions.txt" and "appendLines" in f:
                lines = list(f["appendLines"])
                if stat_desc_lines and lines and lines[0] != "":
                    stat_desc_lines.append("")
                stat_desc_lines.extend(lines)

        for row in pack.get("rows", []):
            table = row["table"]
            if table == "ModType":
                clone_name = row["copyOf"]["Name"]
                s = row["set"]
                mname = s["Name"]
                mkey = slug_key("mt", mname)
                modtype_key_by_name[mname] = mkey
                fields = {k: convert_value(v) for k, v in s.items()}
                modtype_appends.append({"key": mkey, "cloneFromId": clone_name, "fields": fields})

            elif table == "BuffDefinitions":
                clone_id = row["copyOf"]["Id"]
                s = row["set"]
                bid = s["Id"]
                bkey = slug_key("buff", bid)
                fields = {k: convert_value(v) for k, v in s.items()}
                # Keep BuffDefinitions.GrantedStats aligned with StatsKeys so PoE client & BuffRows match.
                if "StatsKeys" in fields and "GrantedStats" not in fields:
                    fields["GrantedStats"] = list(fields["StatsKeys"])
                buff_appends.append({"key": bkey, "cloneFromId": clone_id, "fields": fields})
                stat_names = [x["row"]["Id"] for x in s.get("StatsKeys", [])]
                buff_overlays.append(
                    {
                        "key": bkey,
                        "id": bid,
                        "statRows": [stats_by_id[sn] for sn in stat_names],
                    }
                )

            elif table == "Mods":
                clone_id = row["copyOf"]["Id"]
                s = row["set"]
                mid = s["Id"]
                mkey = slug_key("mod", mid)
                fields = {k: convert_value(v) for k, v in s.items()}
                mod_appends.append({"key": mkey, "cloneFromId": clone_id, "fields": fields})

                stat_entries = []
                for idx in range(1, 9):
                    sk = s.get(f"StatsKey{idx}")
                    if sk is None:
                        break
                    srow = stats_by_id[sk["row"]["Id"]]
                    smin = int(s.get(f"Stat{idx}Min", 0))
                    smax = int(s.get(f"Stat{idx}Max", smin))
                    stat_entries.append([srow, smin, smax])

                mod_type_name = ""
                if isinstance(s.get("ModTypeKey"), dict) and "row" in s["ModTypeKey"]:
                    mod_type_name = s["ModTypeKey"]["row"]["Name"]

                mod_overlays.append(
                    {
                        "key": mkey,
                        "id": mid,
                        "name": s.get("Name", ""),
                        "domain": int(s.get("Domain", 1)),
                        "generationType": int(s.get("GenerationType", 3)),
                        "level": int(s.get("Level", 1)),
                        "modType": mod_type_name,
                        "stats": stat_entries,
                        "tagsKeys": s.get("TagsKeys", []),
                        "implicitTagsKeys": s.get("ImplicitTagsKeys", []),
                        "grantedEffectsPerLevelKeys": s.get("GrantedEffectsPerLevelKeys", []),
                        "ruthlessGrantedEffectLevels": s.get("GrantedEffectRuthless", []),
                    }
                )

    datpatch = {
        "schemaVersion": 1,
        "modId": "excitingitems",
        "tables": {
            "ItemVisualIdentity": {"append": visual_appends},
            "BaseItemTypes": {"append": base_appends},
            "CurrencyItems": {
                "append": currency_appends,
                "modify": currency_modifies,
            },
            "ModType": {"append": modtype_appends},
            "BuffDefinitions": {"append": buff_appends},
            "Mods": {"append": mod_appends},
        },
    }

    patch_path = CLIENT_ASSETS / "patches" / "excitingitems.datpatch.json"
    patch_path.parent.mkdir(parents=True, exist_ok=True)
    patch_path.write_text(json.dumps(datpatch, separators=(",", ":")) + "\n", encoding="utf-8")

    CLIENT_PROJ_DIR.mkdir(parents=True, exist_ok=True)
    stat_desc_path = CLIENT_PROJ_DIR / "stat_descriptions_append.txt"
    stat_desc_text = "\n".join(stat_desc_lines).strip("\n") + "\n"
    stat_desc_path.write_bytes(stat_desc_text.encode("utf-8"))

    DATA_DIR.mkdir(parents=True, exist_ok=True)
    server_overlays = {
        "schemaVersion": 1,
        "orbs": orb_overlays,
        "currencyActions": currency_action_overrides,
        "buffs": buff_overlays,
        "mods": mod_overlays,
    }
    server_path = DATA_DIR / "lece-server-overlays.json"
    server_path.write_text(json.dumps(server_overlays, separators=(",", ":")) + "\n", encoding="utf-8")

    print(
        f"excitingitems LECE pack generated:\n"
        f"  Icons (.dds + .dds.header): {written_icons} pairs\n"
        f"  .it files: {written_its}\n"
        f"  ItemVisualIdentity.append: {len(visual_appends)}\n"
        f"  BaseItemTypes.append: {len(base_appends)}\n"
        f"  CurrencyItems.append: {len(currency_appends)}, modify: {len(currency_modifies)}\n"
        f"  ModType.append: {len(modtype_appends)}\n"
        f"  BuffDefinitions.append: {len(buff_appends)}\n"
        f"  Mods.append: {len(mod_appends)}\n"
        f"  stat_descriptions_append.txt: {len(stat_desc_lines)} lines ({stat_desc_path.stat().st_size} B)\n"
        f"  excitingitems.datpatch.json: {patch_path.stat().st_size} B\n"
        f"  lece-server-overlays.json: {server_path.stat().st_size} B"
    )


if __name__ == "__main__":
    main()
