"""Generates bodyauras LECE pack (datpatch + manifests) from stock LOCAL EXILE/data/client.db."""

from __future__ import annotations

import json
import re
import sqlite3
import struct
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
STOCK_CLIENT_DB = REPO_ROOT.parent / "LOCAL EXILE" / "data" / "client.db"
MOD_DIR = REPO_ROOT / "mods" / "bodyauras"
CLIENT_ASSETS = MOD_DIR / "client-assets"
CLIENT_PROJ_DIR = MOD_DIR / "Client"
DATA_DIR = MOD_DIR / "data"

OUT_DIR = "Metadata/Effects/Mods/bodyauras"
TEMPLATE_BUFF = "visual_display_buff_removed_on_death"
TEMPLATE_BUFF_VISUAL = "celestial_spectres"
WEAPON_PREFERENCE = [
    "OneHandedSwordEPKFile",
    "TwoHandedSwordEPKFile",
    "TwoHandedStaffEPKFile",
    "OneHandedAxeEPKFile",
    "TwoHandedAxeEPKFile",
    "OneHandedMaceEPKFile",
    "TwoHandedMaceEPKFile",
    "ClawEPKFile",
    "DaggerEPKFile",
    "BowEPKFile",
]


def murmur2(data: bytes) -> int:
    m = 0x5BD1E995
    h = len(data) & 0xFFFFFFFF
    i = 0
    while len(data) - i >= 4:
        k = struct.unpack_from("<I", data, i)[0]
        k = (k * m) & 0xFFFFFFFF
        k ^= k >> 24
        k = (k * m) & 0xFFFFFFFF
        h = (h * m) & 0xFFFFFFFF
        h ^= k
        i += 4
    rest = len(data) - i
    if rest == 3:
        h ^= data[i + 2] << 16
    if rest >= 2:
        h ^= data[i + 1] << 8
    if rest >= 1:
        h ^= data[i]
        h = (h * m) & 0xFFFFFFFF
    h ^= h >> 13
    h = (h * m) & 0xFFFFFFFF
    h ^= h >> 15
    return h


def title_of(mtx_id: str, drop: list[str]) -> str:
    piece = mtx_id.rsplit("/", 1)[-1]
    piece = re.sub(r"^Microtransaction", "", piece)
    for suffix in drop:
        if piece.endswith(suffix) and len(piece) > len(suffix):
            piece = piece[: -len(suffix)]
            break
    return re.sub(r"[^A-Za-z0-9]", "", piece)


def main() -> None:
    if not STOCK_CLIENT_DB.exists():
        raise FileNotFoundError(f"Stock client.db not found at {STOCK_CLIENT_DB}")

    db = sqlite3.connect(STOCK_CLIENT_DB).cursor()
    if db.execute("SELECT COUNT(*) FROM BuffDefinitions WHERE Id LIKE 'localexile%'").fetchone()[0] != 0:
        raise RuntimeError(f"Expected unpatched stock client.db at {STOCK_CLIENT_DB}")

    cols = [r[1] for r in db.execute("pragma table_info('ItemVisualEffect')")]
    weapons: list[tuple[str, str, int, str, str]] = []
    seen_hashes: set[int] = set()
    for r in db.execute(
        """SELECT t.Id, t.Name, t.HASH32, m.DDSFile, v.*
           FROM ItemisedVisualEffect i
           JOIN MtxTypeGameSpecific m ON m._row = i.Mtx
           JOIN MtxTypes t ON t._row = m.Type
           JOIN ItemVisualEffect v ON v._row = i.VisualEffect
           WHERE i.VisualEffect IS NOT NULL AND m.Category = 2 AND t.Id NOT LIKE '%LocalExile%'
           ORDER BY t._row"""
    ):
        mtx, name, h, icon = r[:4]
        v = dict(zip(cols, r[4:]))
        if h in seen_hashes:
            continue
        seen_hashes.add(h)
        epk = next((v[p] for p in WEAPON_PREFERENCE if v.get(p)), None) or next(
            iter(json.loads(v["Shield"] or "[]")), None
        )
        if epk:
            weapons.append((mtx, name, int(h), icon, epk))

    characters = db.execute(
        """SELECT t.Id, t.Name, t.HASH32, v.EPKFile
           FROM ItemisedVisualEffect i
           JOIN MtxTypeGameSpecific m ON m._row = i.Mtx
           JOIN MtxTypes t ON t._row = m.Type
           JOIN ItemVisualIdentity v ON v._row = i.VisualIdentity
           WHERE m.Category = 16 AND v.EPKFile != '' AND t.Id NOT LIKE '%LocalExile%'
           ORDER BY t._row"""
    ).fetchall()

    used_keys: set[str] = set()
    used_names: set[str] = set()

    def unique_key(base: str) -> str:
        key, n = base, 2
        while key in used_keys:
            key, n = f"{base}{n}", n + 1
        used_keys.add(key)
        return key

    bv_appends: list[dict] = []
    bd_appends: list[dict] = []
    server_manifest: list[dict] = []
    client_manifest: list[dict] = []

    def add_aura_entries(
        key: str,
        aura_name: str,
        kind: str,
        source_epk: str,
        player_epk: str,
        monster_epk: str,
        cosmetic_hash: int,
        weapon_hash: int,
    ) -> None:
        buff_id = f"localexile_{key}_body_aura"
        bv_key = f"bv_{key}"
        bd_key = f"bd_{key}"

        bv_appends.append(
            {
                "key": bv_key,
                "cloneFromId": TEMPLATE_BUFF_VISUAL,
                "fields": {
                    "Id": buff_id,
                    "EPKFile": player_epk,
                    "EPKFiles1": [monster_epk, monster_epk, monster_epk],
                },
            }
        )
        bd_appends.append(
            {
                "key": bd_key,
                "cloneFromId": TEMPLATE_BUFF,
                "fields": {
                    "Id": buff_id,
                    "BuffVisualsKey": f"$ref:BuffVisuals:{bv_key}",
                },
            }
        )
        server_manifest.append(
            {
                "key": key,
                "name": aura_name,
                "kind": kind,
                "buff": buff_id,
                "buffKey": bd_key,
                "visualKey": bv_key,
                "cosmetic": cosmetic_hash,
                "weapon": weapon_hash,
            }
        )
        client_manifest.append(
            {
                "key": key,
                "kind": kind,
                "sourceEpk": source_epk,
                "playerEpk": player_epk if kind == "weapon" else None,
                "monsterEpk": monster_epk,
            }
        )

    for mtx, name, h, _icon, epk in weapons:
        base_title = title_of(mtx, ["WeaponEffect", "Weapon"])
        key = unique_key(base_title.lower())
        title = base_title + key[len(base_title) :]
        player_epk = f"{OUT_DIR}/{key}_character.epk"
        monster_epk = f"{OUT_DIR}/{key}_monster.epk"
        aura_name = (
            name.replace("Weapon Effect", "Body Aura")
            if "Weapon Effect" in name
            else name.strip() + " Body Aura"
        )
        n = 2
        while aura_name in used_names:
            aura_name = re.sub(r" \(\d+\)$", "", aura_name) + f" ({n})"
            n += 1
        used_names.add(aura_name)

        mtx_id = f"Metadata/Items/MicrotransactionCharacterEffects/LocalExile{title}BodyAura"
        mtx_hash = murmur2(mtx_id.encode("utf-8"))
        add_aura_entries(key, aura_name, "weapon", epk, player_epk, monster_epk, mtx_hash, h)

    for mtx, name, h, epk in characters:
        title = title_of(mtx, ["CharacterEffect", "Character"])
        key = unique_key("ce_" + title.lower())
        monster_epk = f"{OUT_DIR}/{key}_monster.epk"
        add_aura_entries(key, name, "character", epk, epk, monster_epk, int(h), 0)

    datpatch = {
        "schemaVersion": 1,
        "modId": "bodyauras",
        "tables": {
            "BuffVisuals": {"append": bv_appends},
            "BuffDefinitions": {"append": bd_appends},
        },
    }

    patch_path = CLIENT_ASSETS / "patches" / "bodyauras.datpatch.json"
    patch_path.parent.mkdir(parents=True, exist_ok=True)
    patch_path.write_text(json.dumps(datpatch, separators=(",", ":")) + "\n", encoding="utf-8")

    DATA_DIR.mkdir(parents=True, exist_ok=True)
    (DATA_DIR / "bodyauras-manifest.json").write_text(
        json.dumps({"auras": server_manifest}, separators=(",", ":")) + "\n", encoding="utf-8"
    )

    CLIENT_PROJ_DIR.mkdir(parents=True, exist_ok=True)
    (CLIENT_PROJ_DIR / "bodyauras-client-manifest.json").write_text(
        json.dumps({"auras": client_manifest}, separators=(",", ":")) + "\n", encoding="utf-8"
    )

    print(
        f"bodyauras LECE pack generated:\n"
        f"  weapon auras: {len(weapons)}, character auras: {len(characters)}, total: {len(server_manifest)}\n"
        f"  BuffVisuals.append: {len(bv_appends)}, BuffDefinitions.append: {len(bd_appends)}\n"
        f"  datpatch size: {patch_path.stat().st_size} B"
    )


if __name__ == "__main__":
    main()
