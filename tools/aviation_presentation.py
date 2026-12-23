"""Shared player-facing names. Stable template IDs never pass through this layer."""
from __future__ import annotations
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FIGHTERS = (
    ("舰载突击机", "Carrier Strike Craft"),
    ("先进舰载突击机", "Advanced Carrier Strike Craft"),
    ("神经协同舰载突击机", "Neurally Integrated Carrier Strike Craft"),
    ("自主舰载突击机", "Autonomous Carrier Strike Craft"),
)
HANGARS = (
    ("临时航空甲板", "Temporary Flight Deck"),
    ("标准航空机库", "Standard Aviation Hangar"),
    ("综合保障机库", "Integrated Support Hangar"),
    ("自动化航空机库", "Automated Aviation Hangar"),
)
AIRBASES = {
    "Orbital": (("轨道航空港", "Orbital Airbase"), ("综合轨道航空港", "Integrated Orbital Airbase"),
                ("枢纽轨道航空港", "Orbital Aviation Hub")),
    "Surface": (("地面电磁航空港", "Electromagnetic Surface Airbase"), ("重型磁轨航空港", "Heavy Railgun Airbase"),
                ("综合线圈航空基地", "Integrated Coilgun Airbase")),
}
NAMES = {
    "CO_LightAviationWarship": ("轻型航天战舰", "Light Battlecarrier"),
    "CO_AviationBattleship": ("航天战舰", "Battlecarrier"),
    "CO_AviationCapitalShip": ("航天主力舰", "Capital Battlecarrier"),
    "CO_Supercarrier": ("远征母舰", "Expeditionary Carrier"),
    "CO_AviationCommandBridge": ("航空指挥舰桥", "Carrier Command Bridge"),
    "CO_Project_AviationCommand": ("航空指挥舰桥", "Carrier Command Bridge"),
}
for _id, _pair in list(NAMES.items()):
    if not _id.startswith("CO_Project_") and _id != "CO_AviationCommandBridge":
        NAMES[_id.replace("CO_", "CO_Project_", 1)] = _pair
for _i in range(1, 5):
    for _prefix in ("CO_FighterT", "CO_Project_FighterT"):
        NAMES[_prefix + str(_i)] = FIGHTERS[_i - 1]
    NAMES["CO_HangarT" + str(_i)] = HANGARS[_i - 1]
    NAMES["CO_HangarServiceT" + str(_i)] = (HANGARS[_i-1][0] + "旧式服务舱", HANGARS[_i-1][1] + " Retired Service Bay")
for _family, _pairs in AIRBASES.items():
    for _i, _pair in enumerate(_pairs, 1):
        for _prefix in ("CO_", "CO_Project_"):
            NAMES[_prefix + _family + "AirbaseT" + str(_i)] = _pair

def player_text(text: str, language: str) -> str:
    """Translate tier shorthand to actual types in generated visible prose only."""
    en = language == "en"
    if en:
        # Resolve ranges before their trailing single tier can be expanded.
        for i in range(4, 0, -1):
            text = re.sub(rf"T1[-–]T{i}(?:\s+aircraft)?", "aircraft up to " + FIGHTERS[i-1][1], text)
    for i in range(4, 0, -1):
        fighter, hangar = FIGHTERS[i-1][en], HANGARS[i-1][en]
        if en:
            text = re.sub(rf"T{i}\s+(?:carrier strike craft|strike craft|aircraft)(?:\s+designs)?", fighter, text, flags=re.I)
            text = re.sub(rf"T{i}\s+hangars?", hangar, text, flags=re.I)
            text = text.replace(f"up to T{i}", f"up to {fighter}")
            text = text.replace(f"T1-T{i}", f"up to {fighter}")
        else:
            text = text.replace(f"T1至T{i}飞机", f"最高支持{fighter}的飞机")
            text = text.replace(f"最高T{i}飞机", f"{fighter}及以下级别飞机")
            for suffix in ("级舰载突击机", "舰载突击机", "级飞机", "飞机", "战机"):
                text = text.replace(f"T{i}" + suffix, fighter)
            text = text.replace(f"T{i}机库", hangar)
    # Remaining stand-alone level references are human-readable generations.
    text = re.sub(r"(?<![A-Za-z0-9_])T([1-4])(?![A-Za-z0-9_])", lambda m: ("generation " + m[1]) if en else "第" + "一二三四"[int(m[1])-1] + "代", text)
    return text.replace("\r\n", "\n").replace("\n", r"\n")

def editorial_value(identifier: str, field: str, language: str, fallback: str) -> str:
    source = ROOT / "content/aviation-editorial.json"
    if source.exists():
        record = json.loads(source.read_text(encoding="utf-8")).get(identifier, {})
        return player_text(record.get(field, {}).get(language, fallback), language)
    return player_text(fallback, language)

def apply_editorial(templates, names, descriptions, summaries):
    for identifier, pair in NAMES.items():
        if identifier in names:
            names[identifier] = pair
    source = ROOT / "content/aviation-editorial.json"
    if source.exists():
        for identifier, record in json.loads(source.read_text(encoding="utf-8")).items():
            if identifier not in names:
                continue
            for target, key in ((names, "name"), (descriptions, "description"), (summaries, "summary")):
                if key in record:
                    target[identifier] = tuple(record[key][lang] for lang in ("chs", "en"))
    for target in (names, descriptions, summaries):
        for identifier, pair in list(target.items()):
            target[identifier] = (player_text(pair[0], "chs"), player_text(pair[1], "en"))
    for rows in templates.values():
        for row in rows:
            row["friendlyName"] = names[row["dataName"]][1]
