#!/usr/bin/env python3
"""Generate plc_tag_catalog.json from the READONLY PI150-04T CXT export (the only PLC reference).
Usage: python3 -I gen_catalog_04t.py <04T.cxt> <out.json> [legacy_catalog.json]
The legacy catalog (if given) is used ONLY to annotate tags whose name AND address are identical
(legacy SYSBIT cross-reference); it never contributes a tag."""
import sys, re, json, hashlib
cxt, out = sys.argv[1], sys.argv[2]
legacy = sys.argv[3] if len(sys.argv) > 3 else None
raw = open(cxt, 'rb').read()
sha = hashlib.sha256(raw).hexdigest()
text = raw.decode('cp1254', errors='replace').replace('\r', '')
lines = text.split('\n')
SENT = re.compile(r'\$\?St\$Bk\?_#\[\d+\]')
# global symbol list = the largest BEGIN_LIST..END_LIST block followed by VariableCount
blocks, start = [], None
for i, l in enumerate(lines):
    s = l.strip()
    if s.startswith('BEGIN_LIST_'): start = i
    elif s.startswith('END_LIST_') and start is not None:
        blocks.append((start, i)); start = None
a, b = max(blocks, key=lambda x: x[1] - x[0])
m = re.search(r'VariableCount:=(\d+)', lines[b + 1]); declared = int(m.group(1))
entries, cur = [], ''
for l in lines[a + 1:b]:
    cur += (' ' if cur else '') + l.strip() if not SENT.fullmatch(l.strip()) else ''
    if cur.endswith(';') :
        entries.append(SENT.sub('', cur).strip()); cur = ''
assert cur == '', 'dangling entry: ' + cur
assert len(entries) == declared, (len(entries), declared)
AREAS = [(re.compile(r'^(\d+)\.(\d+)$'), 'CIO'), (re.compile(r'^D(\d+)$'), 'D'), (re.compile(r'^H(\d+)\.(\d+)$'), 'HR'),
         (re.compile(r'^H(\d+)$'), 'HR'), (re.compile(r'^A(\d+)\.(\d+)$'), 'AR'), (re.compile(r'^A(\d+)$'), 'AR')]
old = {}
if legacy:
    for t in json.load(open(legacy, encoding='utf-8'))['tags']: old[(t['n'], t['a'])] = t
tags, noaddr, ignored = [], [], []
for e in entries:
    p = e[:-1].split(',', 4)
    name, addr, typ, flag, com = p[0], p[1], p[2], p[3], p[4].strip().strip('"').strip()
    if not addr:
        noaddr.append(name); continue
    mm = re.fullmatch(r'(\d+)\.(\d+)', addr)
    if mm: ar, w, bit = 'CIO', int(mm[1]), int(mm[2])
    elif re.fullmatch(r'\d+', addr): ar, w, bit = 'CIO', int(addr), -1
    else:
        m2 = re.fullmatch(r'([A-Z]+)(\d+)(?:\.(\d+))?', addr)
        if not m2: ignored.append((name, addr)); continue
        ar, w, bit = m2[1], int(m2[2]), int(m2[3]) if m2[3] else -1
    t = {'n': name, 'a': addr, 'ar': ar, 'w': w, 'b': bit, 't': typ, 'c': com, 's': 'PRG', 'e': 'CXT'}
    if 'M TO PLC' in com.upper(): t['d'] = 'M2P'
    lg = old.get((name, addr))
    if lg and 'l' in lg:
        t['e'] = lg['e']; t['l'] = lg['l']
    tags.append(t)
doc = {'source': 'docs/PI150-04T_extracted_READONLY.cxt', 'source_sha256': sha, 'declared_variable_count': declared,
       'without_address': noaddr, 'unparsed_addresses': ignored,
       'note': 'Generated from the PI150-04T CXT symbol table by tools/gen_catalog_04t.py. Legacy SYSBIT annotation only where name+address are identical. No tag is approved for writing.',
       'controller': 'CJ1M CPU12', 'tags': tags}
json.dump(doc, open(out, 'w', encoding='utf-8'), ensure_ascii=False, separators=(',', ':'))
print('entries', len(entries), 'tags', len(tags), 'no-address', len(noaddr), 'unparsed', len(ignored), 'sha', sha)
