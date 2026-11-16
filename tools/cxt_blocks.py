#!/usr/bin/env python3
"""Extract hex data blocks (PLC Settings, IOTable, UnitSetup) from CX-Programmer CXT exports (read-only) and diff them across variants."""
import re, sys, os, json, hashlib, csv
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
SRC = os.path.join(ROOT, 'PLC_Exports'); OUT = os.path.join(ROOT, 'analysis-output', '04-plc-ladder')
V = ['PI150-01T', 'PI150-02T', 'PI150-03T', 'PI150-04T']
def blocks(txt):
    res = {}
    # marker lines like $?St$Bk?_#[2736] appear twice around each block
    pat = re.compile(r'(\w+):=\s*BEGIN\s*Data:=\s*\n(\$[^\n]*#\[(\d+)\])\n(.*?)\n\$[^\n]*#\[\3\]', re.S)
    for m in pat.finditer(txt):
        name = m.group(1); hexs = m.group(4).split()
        b = bytes(int(x, 16) for x in hexs)
        res.setdefault(name, []).append(b)
    # UnitSetup has no BEGIN/Data wrapper
    m = re.search(r'UnitSetup:=\s*\n\$[^\n]*#\[(\d+)\]\n(.*?)\n\$[^\n]*#\[\1\]', txt, re.S)
    if m: res['UnitSetup'] = [bytes(int(x, 16) for x in m.group(2).split())]
    return res
data = {}
for v in V:
    t = open(os.path.join(SRC, v + '.cxp.cxt'), encoding='latin-1').read()
    data[v] = blocks(t)
    cfg = re.search(r'Config:="([^"]*)"', t).group(1)
    data[v]['_config'] = cfg
    data[v]['_name'] = re.search(r'PLC:=\s*BEGIN\s*Name:="([^"]*)"', t).group(1)
rows = []; summ = {}
for v in V:
    summ[v] = {k: (len(x[0]), hashlib.sha256(x[0]).hexdigest()[:16]) for k, x in data[v].items() if not k.startswith('_')}
    summ[v]['config'] = data[v]['_config']; summ[v]['plc_name'] = data[v]['_name']
for blk in ('Data', 'IOTable', 'UnitSetup'):
    pass
# First 'Data' is PLC settings, second is IOTable (document order in file)
def get(v, kind):
    t = open(os.path.join(SRC, v + '.cxp.cxt'), encoding='latin-1').read()
    pat = re.compile(r'\$[^\n]*#\[(\d+)\]\n(.*?)\n\$[^\n]*#\[\1\]', re.S)
    ms = list(pat.finditer(t))[:3]  # document order: PLC Settings, IOTable, UnitSetup
    return [bytes(int(x, 16) for x in m.group(2).split()) for m in ms]
allb = {v: get(v, None) for v in V}
for v in V: summ[v]['hex_blocks'] = [(len(b), hashlib.sha256(b).hexdigest()[:16]) for b in allb[v]]
names = ['PLC_Settings', 'IO_Table', 'UnitSetup(encrypted/compressed?)']
for i, nm in enumerate(names):
    for a in range(len(V)):
        for b in range(a + 1, len(V)):
            A, B = allb[V[a]][i], allb[V[b]][i]
            diffs = [(o, A[o], B[o]) for o in range(min(len(A), len(B))) if A[o] != B[o]]
            rows.append(dict(block=nm, a=V[a], b=V[b], len_a=len(A), len_b=len(B), n_diff_bytes=len(diffs) + abs(len(A) - len(B)),
                             diffs=';'.join(f'0x{o:04X}:{x:02X}->{y:02X}' for o, x, y in diffs[:40])))
os.makedirs(OUT, exist_ok=True)
with open(os.path.join(OUT, 'PLC_SETTINGS_IOTABLE_DIFF.csv'), 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0].keys())); w.writeheader(); w.writerows(rows)
json.dump(summ, open(os.path.join(OUT, 'PLC_SETTINGS_IOTABLE_SUMMARY.json'), 'w'), indent=1, ensure_ascii=False)
for r in rows: print(r['block'], r['a'], r['b'], r['len_a'], r['len_b'], r['n_diff_bytes'], r['diffs'][:200])
print(json.dumps({k: {'cfg': v['config'], 'blocks': v['hex_blocks']} for k, v in summ.items()}, indent=1)[:1500])
