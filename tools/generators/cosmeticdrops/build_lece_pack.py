"""Generates cosmeticdrops LECE client-assets (datpatch + icons + .it files) from content/cosmeticitems.json."""

from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from lece_dds import build_poe_dds_pair_from_png_base64, load_jsonc, write_utf16le_bom_crlf

REPO_ROOT = Path(__file__).resolve().parents[3]
MOD_DIR = REPO_ROOT / "mods" / "cosmeticdrops"
CONTENT_FILE = MOD_DIR / "content" / "cosmeticitems.json"
CLIENT_ASSETS = MOD_DIR / "client-assets"

CURRENCY_IT_BODY = 'version 3\nextends "Metadata/Items/Currency/StackableCurrency"\n'


def main() -> None:
    src = load_jsonc(CONTENT_FILE)

    icon_map = {
        "Art/2DItems/Currency/LocalExile/SealedCosmetic.dds": "Art/2DItems/Currency/Mods/cosmeticdrops/SealedCosmetic.dds",
        "Art/2DItems/Currency/LocalExile/CosmeticCache.dds": "Art/2DItems/Currency/Mods/cosmeticdrops/CosmeticCache.dds",
    }

    for f in src.get("files", []):
        old_path = f["path"]
        new_path = icon_map[old_path]
        dds_bytes, hdr_bytes = build_poe_dds_pair_from_png_base64(f["imageBase64"])
        out_dds = CLIENT_ASSETS / Path(*new_path.split("/"))
        out_hdr = CLIENT_ASSETS / Path(*(new_path + ".header").split("/"))
        out_dds.parent.mkdir(parents=True, exist_ok=True)
        out_dds.write_bytes(dds_bytes)
        out_hdr.write_bytes(hdr_bytes)
        print(f"Wrote {new_path} ({len(dds_bytes)} B) + .header ({len(hdr_bytes)} B)")

    for item_id in (
        "Metadata/Items/Currency/LocalExileSealedCosmetic",
        "Metadata/Items/Currency/LocalExileCosmeticCache",
    ):
        it_path = CLIENT_ASSETS / Path(*(item_id + ".it").split("/"))
        write_utf16le_bom_crlf(it_path, CURRENCY_IT_BODY)
        print(f"Wrote {item_id}.it")

    datpatch = {
        "schemaVersion": 1,
        "modId": "cosmeticdrops",
        "tables": {
            "ItemVisualIdentity": {
                "append": [
                    {
                        "key": "localexile_sealed_cosmetic_visual",
                        "cloneFromId": "StackedDeck",
                        "fields": {
                            "Id": "LocalExileSealedCosmetic",
                            "DDSFile": icon_map["Art/2DItems/Currency/LocalExile/SealedCosmetic.dds"],
                            "Pickup_AchievementItemsKeys": [],
                            "Identify_AchievementItemsKeys": [],
                            "Corrupt_AchievementItemsKeys": [],
                            "KalandraAchievement": [],
                            "HeistAchievement": [],
                        },
                    },
                    {
                        "key": "localexile_cosmetic_cache_visual",
                        "cloneFromId": "StackedDeck",
                        "fields": {
                            "Id": "LocalExileCosmeticCache",
                            "DDSFile": icon_map["Art/2DItems/Currency/LocalExile/CosmeticCache.dds"],
                            "Pickup_AchievementItemsKeys": [],
                            "Identify_AchievementItemsKeys": [],
                            "Corrupt_AchievementItemsKeys": [],
                            "KalandraAchievement": [],
                            "HeistAchievement": [],
                        },
                    },
                ]
            },
            "BaseItemTypes": {
                "append": [
                    {
                        "key": "localexile_sealed_cosmetic",
                        "cloneFromId": "Metadata/Items/DivinationCards/DivinationCardDeck",
                        "fields": {
                            "Id": "Metadata/Items/Currency/LocalExileSealedCosmetic",
                            "Name": "Sealed Cosmetic",
                            "DropLevel": 1,
                            "SoundEffect": 34,
                            "ItemVisualIdentity": "$ref:ItemVisualIdentity:localexile_sealed_cosmetic_visual",
                            "VendorRecipe_AchievementItems": [],
                            "Identify_AchievementItems": [],
                            "IdentifyMagic_AchievementItems": [],
                        },
                    },
                    {
                        "key": "localexile_cosmetic_cache",
                        "cloneFromId": "Metadata/Items/DivinationCards/DivinationCardDeck",
                        "fields": {
                            "Id": "Metadata/Items/Currency/LocalExileCosmeticCache",
                            "Name": "Cosmetic Cache",
                            "DropLevel": 1,
                            "SoundEffect": 34,
                            "ItemVisualIdentity": "$ref:ItemVisualIdentity:localexile_cosmetic_cache_visual",
                            "VendorRecipe_AchievementItems": [],
                            "Identify_AchievementItems": [],
                            "IdentifyMagic_AchievementItems": [],
                        },
                    },
                ]
            },
            "CurrencyItems": {
                "append": [
                    {
                        "key": "localexile_sealed_cosmetic_currency",
                        "cloneFromId": "Metadata/Items/DivinationCards/DivinationCardDeck",
                        "fields": {
                            "BaseItemTypesKey": "$ref:BaseItemTypes:localexile_sealed_cosmetic",
                            "StackSize": 1,
                            "CurrencyTab_StackSize": 1,
                            "Description": "A cosmetic, sealed. What is inside was decided where it dropped.",
                            "Directions": "Right click to break the seal and unlock the cosmetic inside.",
                            "Usage_AchievementItemsKeys": [],
                            "Possession_AchievementItemsKey": None,
                        },
                    },
                    {
                        "key": "localexile_cosmetic_cache_currency",
                        "cloneFromId": "Metadata/Items/DivinationCards/DivinationCardDeck",
                        "fields": {
                            "BaseItemTypesKey": "$ref:BaseItemTypes:localexile_cosmetic_cache",
                            "StackSize": 20,
                            "CurrencyTab_StackSize": 5000,
                            "Description": "A cache of cosmetics from across Wraeclast",
                            "Directions": "Right click to open it and unlock a random cosmetic.",
                            "Usage_AchievementItemsKeys": [],
                            "Possession_AchievementItemsKey": None,
                        },
                    },
                ]
            },
        },
    }

    patch_path = CLIENT_ASSETS / "patches" / "cosmeticdrops.datpatch.json"
    patch_path.parent.mkdir(parents=True, exist_ok=True)
    patch_path.write_text(json.dumps(datpatch, indent=2) + "\n", encoding="utf-8")
    print(f"Wrote {patch_path}")


if __name__ == "__main__":
    main()
