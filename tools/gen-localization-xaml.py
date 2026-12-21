#!/usr/bin/env python3
"""Turns the language packs (DiscordBridge/lang/labels.<locale>.json, from the dashboard's generator) into Playnite localization
files (DiscordBridge/Localization/<playnite code>.xaml). Run from the solution root after a generator run.

Keys per catalog element: LOCDiscordBridge_<Name> (short button text, only when Discord's English for it is one word — a button
reads "Mute", not "Start Voice Call") and LOCDiscordBridge_<Name>_Long (Discord's phrase as it is). Lists/captions take the phrase
as their short text too. LOCDiscordBridge_Status_<status> = presence words. Only Discord-derived keys are written; every other key
stays as Playnite resolves it from the hand-written en_US.xaml (merged first). en_US.xaml is never written here."""
import json, pathlib, re
from xml.sax.saxutils import escape

root = pathlib.Path(__file__).resolve().parent.parent
packs_dir = root / "DiscordBridge" / "lang"
out_dir = root / "DiscordBridge" / "Localization"
catalog = (root / "DiscordBridge" / "Plugin" / "ElementCatalog.cs").read_text(encoding="utf-8")
TOGGLES = re.findall(r'\bG\("(\w+)"', catalog)
BUTTONS = set(re.findall(r'\bB\("(\w+)"', catalog)) | set(TOGGLES) | {n + s for n in TOGGLES for s in ("On", "Off")}   # toggles and their faces read like buttons

# Discord locale -> Playnite 10.63 language id. Discord locales Playnite lacks (en-GB es-419 hi th) and Playnite languages Discord
# lacks (ar_SA ca_ES et_EE fa_IR gl_ES he_IL id_ID mr_IN pt_PT sk_SK sr_SP) get no file: Playnite shows English for them.
PLAYNITE = {
    "da": "da_DK", "de": "de_DE", "es-ES": "es_ES", "fr": "fr_FR", "hr": "hr_HR",
    "it": "it_IT", "lt": "lt_LT", "hu": "hu_HU", "nl": "nl_NL", "no": "no_NO", "pl": "pl_PL", "pt-BR": "pt_BR", "ro": "ro_RO", "fi": "fi_FI",
    "sv-SE": "sv_SE", "vi": "vi_VN", "tr": "tr_TR", "cs": "cs_CZ", "el": "el_GR", "bg": "bg_BG", "ru": "ru_RU", "uk": "uk_UA",
    "zh-CN": "zh_CN", "ja": "ja_JP", "zh-TW": "zh_TW", "ko": "ko_KR",
}

# catalog element name -> (pack section, pack key, optional suffix). First label of a list is used. Suffix entries are composed
# ("<volume field> +") and always short.
MAP = {
    # buttons: learned icons' aria-labels
    "Mute": ("Actions", "mute"), "Deafen": ("Actions", "deafen"), "Leave": ("Actions", "disconnect"),
    "Camera": ("Actions", "camera"), "VideoCall": ("Actions", "startVideoCall"),
    "Share": ("Actions", "shareScreen"), "ShareOn": ("Actions", "shareScreen"), "ShareOff": ("Actions", "stopStreaming"),
    "Reply": ("Actions", "reply"), "Edit": ("Actions", "edit"), "Delete": ("Actions", "delete"), "React": ("Actions", "addReaction"),
    "Pinned": ("Actions", "pins"), "DiscordSettings": ("Actions", "settings"),
    # explicit states: the Voice & Video sounds list names them in every locale
    "MuteOn": ("SettingsFields", "sounds_list_item_mute"), "MuteOff": ("SettingsFields", "sounds_list_item_unmute"),
    "DeafenOn": ("SettingsFields", "sounds_list_item_deafen"), "DeafenOff": ("SettingsFields", "sounds_list_item_undeafen"),
    # UI terms read at fixed positions (Friends page, DM/channel context menus)
    "Call": ("Terms", "call"),
    "FriendsOnline": ("Terms", "friendsOnline"), "FriendsAll": ("Terms", "friendsAll"), "FriendsPending": ("Terms", "friendsPending"),
    "FriendsBlocked": ("Terms", "friendsBlocked"),
    "DmMember": ("Terms", "message"), "Dms": ("Terms", "directMessages"),
    "Friends": ("Terms", "friends"), "ReadChannel": ("Terms", "markAsRead"), "ReadServer": ("Terms", "markAsRead"),
    # devices and volumes: Voice & Video fields by anchor key
    "InputDevice": ("SettingsFields", "voice_microphone_input_select"),
    "OutputDevice": ("SettingsFields", "voice_speakers_output_select"),
    "CameraDevice": ("SettingsFields", "camera_selection_setting"),
    "InputVolume": ("SettingsFields", "voice_input_volume_setting"), "OutputVolume": ("SettingsFields", "voice_output_volume_setting"),
}
STATUSES = ("online", "idle", "dnd", "offline", "streaming")


def first(v):
    if isinstance(v, list):
        return v[0] if v else None
    return v


def phrase(pack, spec):
    return first(pack.get(spec[0], {}).get(spec[1]))


SEPARATORS = ",、，،·"   # comma, ideographic comma, fullwidth comma, Arabic comma, middle dot


def status_word(labels):
    # the labeled ancestor yields "<name><comma> <Status>" plus unrelated strings; keep what follows the last comma-like separator,
    # then the shortest candidate without digits (never a user name)
    cands = []
    for s in labels or []:
        if not s:
            continue
        idx = max(s.rfind(c) for c in SEPARATORS)
        s = s[idx + 1:].strip() if idx >= 0 else s.strip()
        if s and not re.search(r"\d", s):
            cands.append(s)
    return min(cands, key=len) if cands else None


def emit(pack, en):
    out = {}
    for name, spec in MAP.items():
        v = phrase(pack, spec)
        if not v:
            continue
        if len(spec) > 2:
            out["LOCDiscordBridge_" + name] = v + spec[2]
            continue
        en_v = phrase(en, spec) or ""
        if name not in BUTTONS or len(en_v.split()) == 1:   # decided on Discord's English, once; runtime stays language-agnostic
            out["LOCDiscordBridge_" + name] = v
        out["LOCDiscordBridge_" + name + "_Long"] = v
    for st in STATUSES:
        w = status_word(pack.get("Statuses", {}).get(st, []))
        if w:
            out["LOCDiscordBridge_Status_" + st] = w
    return out


def write(code, strings, native, locale):
    lines = ['<?xml version="1.0"?>',
             '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"',
             '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"',
             '                    xmlns:sys="clr-namespace:System;assembly=mscorlib">',
             f'    <!-- generated by tools/gen-localization-xaml.py from lang/labels.{locale}.json ({native}); do not edit. Keys missing here resolve to en_US.xaml. -->']
    for k in sorted(strings):
        lines.append(f'    <sys:String x:Key="{k}">{escape(strings[k])}</sys:String>')
    lines.append("</ResourceDictionary>")
    (out_dir / f"{code}.xaml").write_text("\n".join(lines) + "\n", encoding="utf-8")


out_dir.mkdir(exist_ok=True)
packs = {}
for f in sorted(packs_dir.glob("labels.*.json")):
    if f.name != "labels.all.json":
        pack = json.loads(f.read_text(encoding="utf-8"))
        packs[pack.get("Locale") or f.stem.split(".", 1)[1]] = pack
en = packs.get("en-US")
if en is None:
    raise SystemExit("labels.en-US.json missing: the short/long decision needs Discord's English")
written, skipped = [], []
for locale, pack in packs.items():
    code = PLAYNITE.get(locale)
    if not code:
        skipped.append(locale)
        continue
    strings = emit(pack, en)
    write(code, strings, pack.get("NativeName", ""), locale)
    written.append((code, len(strings)))

print(f"wrote {len(written)} files to {out_dir}: " + ", ".join(f"{c} ({n})" for c, n in written))
if skipped:
    print("no Playnite language for: " + ", ".join(skipped))
