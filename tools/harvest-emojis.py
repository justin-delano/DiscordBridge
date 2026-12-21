"""Dev only: the standard emoji catalog from Discord's own picker -> DiscordBridge/emojis.json (shipped).

Needs the dashboard running and logged in, and Discord's emoji picker open in its web session (right-click a message -> Add Reaction).
Drives tools/harvest-emojis.js through the harness (`webjsfile`) until the grid stops scrolling, then writes
{"categories": [keys in the picker's order], "emojis": [{"c": key, "n": [shortcodes], "u": "1f44d"}]} (code points in hex, joined by '-').
Recent and server sections are left out: they belong to the account, not the catalog.
Run: py -3 -I tools/harvest-emojis.py
"""
import json
import os
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
STEP = os.path.join(ROOT, 'tools', 'harvest-emojis.js')
OUT = os.path.join(ROOT, 'DiscordBridge', 'emojis.json')
STANDARD = ['people', 'nature', 'food', 'activity', 'travel', 'objects', 'symbols', 'flags']


def harness(*args):
    r = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(ROOT, 'tools', 'harness.ps1'), *args], capture_output=True)
    text = r.stdout.decode('utf-8', 'replace').strip()
    value = json.loads(text, strict=False)
    return json.loads(value, strict=False) if isinstance(value, str) else value


def main():
    harness('eval', '(window.__harv = null, window.__harvRead = false, true)')
    for step in range(400):
        r = harness('webjsfile', STEP)
        if not isinstance(r, dict) or r.get('error'):
            sys.exit('harvest step failed: %r' % (r,))
        if r.get('done'):
            break
    harness('eval', '(window.__harvRead = true)')
    r = harness('webjsfile', STEP)
    harness('eval', '(window.__harv = null, window.__harvRead = false, true)')
    if not isinstance(r, dict) or 'emojis' not in r:
        sys.exit('harvest read failed: %r' % (r,))
    seen, emojis = set(), []
    for e in r['emojis']:
        if e['c'] in STANDARD and e['u'] and e['u'] not in seen:
            seen.add(e['u'])
            emojis.append({'c': e['c'], 'n': e['n'], 'u': e['u']})
    missing = [c for c in STANDARD if c not in r['categories']]
    if missing:
        sys.exit('categories not seen: %s (got %s)' % (missing, r['categories']))
    with open(OUT, 'w', encoding='utf-8', newline='\n') as f:
        json.dump({'categories': STANDARD, 'emojis': emojis}, f, ensure_ascii=True, separators=(',', ':'))
    counts = {c: sum(1 for e in emojis if e['c'] == c) for c in STANDARD}
    print('%d emojis -> %s %s' % (len(emojis), OUT, counts))


if __name__ == '__main__':
    main()
