#!/usr/bin/env python3
"""Regenerates ELEMENTS.md from the element catalog, the item models and the x:Keys of Themes/*.xaml. Run from the solution root."""
import re, pathlib

root = pathlib.Path(__file__).resolve().parent.parent
src = root / "DiscordBridge"
def read(*parts): return (src.joinpath(*parts)).read_text(encoding="utf-8-sig")
cat = read("Plugin", "ElementCatalog.cs") + read("Plugin", "ElementCatalog.Flags.cs")
models = "".join(read(*p) for p in (("Discord", "Models.cs"), ("Discord", "Models.Messages.cs"), ("Discord", "Models.Media.cs"), ("Discord", "Models.Polls.cs"), ("Discord", "Models.State.cs"), ("Discord", "EmojiCatalog.cs"),
                                     ("Discord", "Notifications.cs"), ("Discord", "Emoji.cs"), ("Discord", "Cache", "CacheStore.Messages.cs"),
                                     ("Plugin", "BridgeViewModel.Reactors.cs"), ("Plugin", "BridgeViewModel.Search.cs")))

def unq(s): return s.replace('\\"', '"')
STR = r'"((?:[^"\\]|\\.)*)"'
def args(n): return r',\s*'.join([STR] * n)
B = re.compile(r'B\(' + args(3) + r'\)')
L = re.compile(r'L\(' + STR + r',\s*' + STR + r',\s*(?:' + STR + r'|null),\s*' + STR + r'(?:,\s*load:\s*' + STR + r')?(?:,\s*reloadOn:\s*' + STR + r')?(?:,\s*wrap:\s*true)?\)')
TXI = re.compile(r'([TXIS])\(' + args(3) + r'\)')
G = re.compile(r'G\(' + args(4) + r',\s*(?:' + STR + r'|null),\s*' + STR + r'\)')   # a tab (no LabelPath) passes null
P = re.compile(r'P\(' + args(3) + r'\)')
V = re.compile(r'V\(' + args(5) + r'\)')
C = re.compile(r'C\(' + args(5) + r'(?:,\s*' + STR + r')?\)')
K = re.compile(r'K\(' + args(2) + r'\)')
COMP = re.compile(r'new Element\(' + STR + r',\s*Kind\.Composite,[^"]*' + STR + r'\)')
FLAG = re.compile(r'F\((\w+),\s*' + STR + r',\s*' + STR + r'\)')

def cell(s):
    """A table cell: a raw `|` would end it."""
    return s.replace("|", "\\|")

def short(d):
    """The doc's first clause, never cut inside brackets or quotes: this file is a lookup table; the catalog keeps the whole sentence (it is also the tooltip)."""
    d = unq(d); depth = 0; quoted = False
    for i, ch in enumerate(d):
        if ch == '"': quoted = not quoted
        elif ch in "([{<": depth += 1
        elif ch in ")]}>" and depth: depth -= 1
        elif ch in ".;" and not depth and not quoted and d[i + 1:i + 2] == " " and i and not d[i - 1].isdigit() and d[i - 1] != ".": return d[:i]
    return d

def sentence(s): s = s.strip(); return s[0].upper() + s[1:] + ("" if s.endswith(".") else ".") if s else ""

ITEMS = {"Servers": "ServerInfo", "ServerRail": "ServerInfo", "Channels": "ChannelInfo", "Dms": "DmInfo", "Friends": "FriendInfo", "Messages": "MessageInfo",
         "Pinned": "MessageInfo", "HistoryMessages": "MessageInfo", "Members": "MemberInfo", "Posts": "PostInfo", "ShareSources": "ShareSource", "VoiceUsers": "VoiceUser",
         "SearchResults": "Hit", "HistoryConversations": "Conversation", "SelectedActions": "ItemAction", "Reactors": "ReactorInfo", "ReactorsTabs": "ReactorsTab",
         "Notifications": "DiscordNotification", "EmojiCategories": "EmojiCategory", "EmojiBrowser": "EmojiInfo", "Gifs": "GifInfo", "ComposeSuggestions": "suggested items"}

# ---------- elements, by the catalog's section comments ----------
body = cat[cat.index("Element[] All"):cat.index("class Flag")]
sections = []   # [title, note, rows]
icons = []      # elements that also have a <Name>Icon face
for line in body.splitlines():
    s = line.strip()
    m = re.match(r'// -+ (.+?) -+$', s)
    if m: sections.append([m.group(1), "", []]); continue
    if s.startswith("//") and sections and not sections[-1][2]: sections[-1][1] += " " + s[2:].strip(); continue
    if not sections: continue
    rows = sections[-1][2]
    if (m := G.match(s)):
        name, on, off, st, lab, doc = m.groups()
        rows.append((name, "Toggle", f"`{on}` / `{off}`, checked = `{st}`", short(doc)))
    elif (m := P.match(s)):
        name, panel, doc = m.groups()
        rows.append((name, "Toggle", f"`panel.{panel}:on` / `:off`, checked = `{panel[0].upper() + panel[1:]}Shown`", short(doc)))
    elif (m := V.match(s)):
        name, path, cmd, mx, doc = m.groups()
        rows.append((name, "Slider", f"`{path}`, sets `{cmd}:<n>`", short(doc)))
    elif (m := C.match(s)):
        name, path, cmd, gate, doc, load = m.groups()
        rows.append((name, "Choice", f"`{path}`, picks `{cmd}:<name>`" + (f", opening runs `{load}`" if load else ""), short(doc)))
    elif (m := B.match(s)):
        name, cmd, doc = m.groups()
        rows.append((name, "Button", f"`{cmd}`", short(doc)))
    elif (m := L.match(s)):
        name, path, opn, doc, load, again = m.groups()
        rows.append((name, "List", f"`{path}` of {ITEMS.get(name, '?')}" + (f", opens `{opn}`" if opn else "") + (f", loads `{load}` when shown" if load else ""), short(doc)))
    elif (m := TXI.match(s)):
        k, name, path, doc = m.groups()
        rows.append((name, {"T": "Text", "X": "TextBox", "I": "Image", "S": "Search"}[k], f"`{path}`", short(doc)))
    elif (m := COMP.match(s)) or (m := K.match(s)):
        rows.append((m.group(1), "Composite", "", short(m.group(2))))
    else: continue
    if ".Icon(" in s and rows[-1][1] in ("Button", "Toggle"): icons.append(rows[-1][0])
for sec in sections: sec[1] = re.sub(r'\s*TODO\([^)]*\):.*?(\.\s|$)', ' ', sec[1]).strip()   # a TODO is for the maintainer
n_elements = sum(len(r) for _, _, r in sections)

# ---------- state flags, by group ----------
consts = dict(re.findall(r'(\w+) = "([^"]+)"', cat[cat.index("private const string"):cat.index("Flag[] State")]))
groups = {}
for g, name, doc in FLAG.findall(cat[cat.index("Flag[] State"):]):
    groups.setdefault(consts[g], []).append((name, unq(doc)))
n_state = sum(len(v) for v in groups.values())

# ---------- item types ----------
PROP = re.compile(r'(?<![\w.])public (?!static |class |sealed |event |const )(?:override |virtual )?([\w.\[\]?]+(?:<[^\n]*?>)?\??) (\w+)\s*(?:\{\s*get|=>)')
def props(cls):
    m = re.search(r'^( *)public (?:sealed |static |partial )*class ' + cls + r'\b', models, re.M)
    if not m: return None
    body = models[m.end():models.index("\n" + m.group(1) + "}", m.end())]
    out = []
    for t, n in PROP.findall(body):
        if n not in out: out.append(n)
    return out
types = ["ServerInfo", "ChannelInfo", "DmInfo", "FriendInfo", "MemberInfo", "PostInfo", "MessageInfo", "ReactionInfo", "PollInfo", "PollAnswer", "AttachmentInfo",
         "EmbedInfo", "ButtonInfo", "StickerInfo", "GifInfo", "TextPart", "LinkInfo", "RoleMentionInfo", "SystemInfo", "PersonInfo", "VoiceUser", "VoiceState", "ComposerState", "DeviceInfo",
         "ShareSource", "ReactorInfo", "ReactorsTab", "EmojiCategory", "EmojiInfo", "ItemAction", "DiscordNotification", "StatusChoice", "SearchScope", "Hit", "Conversation"]
where = {"TextPart": "`Parts`, `ReplyParts`", "LinkInfo": "`MessageInfo.Links`", "RoleMentionInfo": "`MessageInfo.RoleMentions`", "SystemInfo": "`MessageInfo.SystemInfo`",
         "PersonInfo": "`SystemInfo.People`", "ReactionInfo": "`MessageInfo.Reactions`", "PollInfo": "`MessageInfo.Poll`", "PollAnswer": "`PollInfo.Answers`",
         "AttachmentInfo": "`MessageInfo.Attachments`", "EmbedInfo": "`MessageInfo.Embeds`", "ButtonInfo": "`MessageInfo.Buttons`", "StickerInfo": "`MessageInfo.Stickers`", "VoiceState": "`Voice`",
         "ComposerState": "`Composer`", "DeviceInfo": "`InputDevices`, `OutputDevices`, `CameraDevices`", "StatusChoice": "`StatusChoices`",
         "SearchScope": "`Find<Scope>`: `Query` two-way, `Suggestions` = the items themselves", "Conversation": "`Id` = `@me/<dm>` or `<guild>/<channel>`",
         "DiscordNotification": "`LastNotification`"}
for t in types:
    lists = ", ".join(f"`{lst}`" for lst, it in ITEMS.items() if it == t)
    if lists: where[t] = ", ".join(x for x in [lists, where.get(t)] if x)

md = ["# Theme elements reference", "",
"Generated by `tools/gen-elements-md.py` from the element catalog, the item models and `Themes\\*.xaml`; edit those, not this file. How to use them: `THEME-GUIDE.md`.", "",
"- [Elements](#elements): `<ContentControl x:Name=\"DiscordBridge_<Name>\"/>`",
"- [State](#state): `{PluginSettings Plugin=DiscordBridge, Path=<Name>}`",
"- [Item properties](#item-properties): what a row template binds",
"- [Theme resources](#theme-resources): keys you may define, keys the plugin publishes", "",
"## Elements", "",
"A button's text is `LOCDiscordBridge_<Name>`; a toggle's face is `<Name>On` / `<Name>Off` (the action a press performs) and `IsChecked` mirrors the state.",
"Commands go through `Run`, so your own controls can use them: `Command=\"{PluginSettings Plugin=DiscordBridge, Path=Run}\" CommandParameter=\"voice.leave\"`.", "",
"Other faces: `DiscordBridge_<Name>Icon` (a flat glyph, its text in the tooltip) and `DiscordBridge_<Name>Row` (glyph + text as a menu row), for " + ", ".join(f"`{n}`" for n in icons) + ".", ""]
for title, note, rows in sections:
    md += [f"### {title}", ""]
    if note: md += [sentence(note), ""]
    md += ["| Element | Kind | What it is | Binds / runs |", "|---|---|---|---|"]
    md += [f"| `{n}` | {k} | {cell(d)} | {cell(b)} |" for n, k, b, d in rows]
    md.append("")

md += ["## State", "", "Nested paths work (`SelectedDm.Name`, `Voice.ChannelText`).", ""]
for g, flags in groups.items():
    md += [f"### {g}", "", "| Property | Meaning |", "|---|---|"]
    md += [f"| `{n}` | {cell(d)} |" for n, d in flags]
    md.append("")

md += ["## Item properties", "", "URLs are empty when no picture is known. Most items also have `Actions` (what can be done with it now), `Do[<verb>]` and their commands as strings for `Run`.", ""]
for t in types:
    ps = props(t)
    if ps is None: raise SystemExit(f"no class {t}")
    md.append(f"- `{t}`" + (f" ({where[t]})" if t in where else "") + ": " + ", ".join(f"`{n}`" for n in ps))
md.append("")
verbs = read("Discord", "ItemVerbs.cs")
verbs = [l.strip()[4:].replace("&lt;", "<").replace("&gt;", ">") for l in verbs[:verbs.index("</summary>")].splitlines() if re.match(r'\s*/// (Messages|DMs|Channels|Reactions|Devices|System rows.[^:]*):', l)]
md += ["`Do[<verb>]` is an item's command for that verb as a `Run` parameter, null when the verb does not apply to it, which disables the button "
       "(`Do[edit]` greys out on other people's messages; pin and unpin are both offered, `Actions` knows which applies): "
       "`CommandParameter=\"{Binding Do[react:👍]}\"` reacts 👍 to the row's message.", ""] + [f"- {l}" for l in verbs] + [""]

# ---------- theme resources: the x:Keys of Themes/*.xaml ----------
def xaml_keys(path):
    """Top-level keyed resources in file order: (tag, key, target, value, comment). The comment is the one on its line or just above it, else
    its "=====" group's; XAML examples in it are dropped (the keys and kinds say how to use them)."""
    out, comment, group, buf, seen_group = [], None, None, None, set()
    def text(c):
        c = re.sub(r'^<!--\s*|\s*-->.*$', '', c)
        c = re.sub(r':?\s*<[A-Z][^<>]*?/>', '', c)   # an example element
        return re.sub(r'^=+\s*|\s*=+$', '', c).strip().rstrip(":")
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        s = line.strip()
        if buf is not None or s.startswith("<!--"):
            buf = (buf or []) + [s]
            if "-->" not in s: continue
            c = text(" ".join(buf)); buf = None
            if "=====" in s or (c and "=====" in line): group, comment = c, None; seen_group = {k for _, k, _, _, _ in out}
            else: comment = c
            continue
        m = re.match(r'    <([\w:]+) x:Key="(DiscordBridge_\w+)"(?:.*?TargetType="([\w:]+)")?', line)
        if m:
            tail = re.search(r'<!--\s*(.*?)\s*-->\s*$', line)
            value = re.search(r'Color="([^"]+)"|>([^<]+)</', line)
            own = text(tail.group(0)) if tail else comment
            if not own and m.group(1) in ("Style", "DataTemplate"):   # a comment over a run of like keys covers them all, else the "=====" group's
                own = next((d for tg, k, tt, v, d in reversed(out) if (tg, tt) == (m.group(1), m.group(3)) and k not in seen_group), None) if out else None
                own = own or group
            elif not own and all(k in seen_group for _, k, _, _, _ in out): own = group   # the first key of a group
            out.append((m.group(1), m.group(2), m.group(3), value and (value.group(1) or value.group(2)), own))
        if s: comment = None
    return out

def esc(s): return cell(s).replace("<", "&lt;").replace(">", "&gt;")
FILES = [("DefaultTemplates.xaml", "brushes, fonts, the Run command, base styles, row containers"), ("Pieces.xaml", "small pieces for a row of your own"),
         ("Cards.xaml", "a message's cards"), ("Messages.xaml", "the message row and its parts"), ("Rows.xaml", "the default rows of the lists"),
         ("Sidebar.xaml", "the composites")]
res = ["## Theme resources", "",
"Keys the plugin reads when your theme defines them; each is optional:", "",
"| Key | Target |", "|---|---|",
"| `DiscordBridge_ButtonStyle`, `_ToggleStyle`, `_ListStyle`, `_TextStyle`, `_TextBoxStyle`, `_ComboBoxStyle`, `_SliderStyle` | the element's control (`_ListStyle` also drops the built-in row containers) |",
"| `DiscordBridge_ImageStyle` | Border (Image elements) |",
"| `DiscordBridge_ComposeBoxStyle` | RichTextBox (`ComposeBox`) |",
"| `DiscordBridge_IconButtonStyle`, `_RowButtonStyle` | ButtonBase (every `<Name>Icon` / `<Name>Row` face), else `_DefaultIconButtonStyle` / `_DefaultRowButtonStyle` |",
"| `DiscordBridge_SwitchStyle` | ToggleButton (text switches: `ReplyPing`), else `_DefaultSwitchStyle` |",
"| `DiscordBridge_ContextMenuStyle`, `_MenuItemStyle` | the lists' right-click menu (`Tag` = the action's `Key`) |",
"| `DiscordBridge_Template_<List>` | DataTemplate: that list's rows (also where `_RowStyle` / `_RowsStyle` name the list), else `_DefaultTemplate_<List>` |",
"| `DiscordBridge_ItemStyle_<List>` | ListBoxItem: that list's row container, else `_DefaultItemStyle_<List>` |", "",
"Published by the plugin: `DiscordBridge_Glyph_<Element>` (each element's glyph, a string in `DiscordBridge_IconFont`).", "",
"Published in the plugin folder's `Themes\\`, read and copied from by themes; your key of the same name wins, also inside the built-in rows and composites:", ""]
for fname, what in FILES:
    keys = xaml_keys(src / "Themes" / fname)
    rows, folded = [], {}
    for tag, key, target, value, comment in keys:
        short_key = key[len("DiscordBridge_"):]
        fold = next((f for f in ("DefaultItemStyle_", "StatusBrush_", "Composite_") if short_key.startswith(f)), None)
        if tag.startswith("db:"): fold = "Converter"
        if fold:
            if fold not in folded: folded[fold] = []; rows.append(("fold", fold))
            folded[fold].append(short_key[len(fold):] if fold != "Converter" else short_key)
            continue
        kind = {"StaticResource": "alias", "x:Static": "command"}.get(tag, tag + (f" ({target})" if target else f" `{value}`" if value else ""))
        if tag == "StaticResource": comment = "the same as " + re.search(r'ResourceKey="(\w+)"', (src / "Themes" / fname).read_text(encoding="utf-8-sig").split(key, 1)[1]).group(1)
        rows.append(("row", (key, kind, comment or "")))
    res += [f"### {fname}", "", sentence(what), "", "| Key | Kind | What |", "|---|---|---|"]
    for k, v in rows:
        if k == "row": res.append(f"| `{v[0]}` | {v[1]} | {esc(v[2])} |")
        elif v == "DefaultItemStyle_": res.append("| `DiscordBridge_DefaultItemStyle_<List>` | Style (ListBoxItem) | the built-in row container of " + ", ".join(f"`{x}`" for x in folded[v]) + " |")
        elif v == "StatusBrush_": res.append("| `DiscordBridge_StatusBrush_<code>` | SolidColorBrush | Discord's presence colors: " + ", ".join(f"`{x}`" for x in folded[v]) + " |")
        elif v == "Composite_": res.append("| `DiscordBridge_Composite_<Name>` | DataTemplate | the composites (see Elements → Composites): " + ", ".join(f"`{x}`" for x in folded[v]) + " |")
        else: res.append("| " + ", ".join(f"`_{x}`" for x in folded[v]) + " | converters | the keyed pieces' own; a theme binds the pieces, never these |")
    res.append("")
md += res

(root / "ELEMENTS.md").write_text("\n".join(md), encoding="utf-8")
print(f"{n_elements} elements, {n_state} state properties")
