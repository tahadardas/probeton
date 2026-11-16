#!/usr/bin/env python3
"""Phase 0 - read-only inventory. Reads Probeton/ (never writes there). Output: analysis-output/01-inventory"""
import csv, hashlib, os, sys, datetime, collections, json
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
SRC = os.path.join(ROOT, 'Probeton')
OUT = os.path.join(ROOT, 'analysis-output', '01-inventory')
KIND = {'.dbf':'FoxPro table','.fpt':'FoxPro memo','.cdx':'FoxPro index','.frx':'FoxPro report','.frt':'FoxPro report memo',
 '.exe':'PE executable','.dll':'PE library','.ocx':'ActiveX','.cxp':'CX-Programmer project','.ipp':'NS-Designer project','.ipw':'NS-Designer part',
 '.ini':'INI','.bak':'backup','.pdf':'PDF','.bmp':'image','.ico':'image','.jpg':'image','.gif':'image','.wav':'audio','.scx':'FoxPro form (compiled)','.sct':'FoxPro form memo'}
def sha(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for b in iter(lambda: f.read(1 << 20), b''): h.update(b)
    return h.hexdigest()
rows = []
for dp, dn, fn in os.walk(SRC):
    dn.sort()
    for n in sorted(fn):
        p = os.path.join(dp, n); st = os.stat(p); rel = os.path.relpath(p, SRC).replace('\\', '/')
        ext = os.path.splitext(n)[1].lower()
        rows.append(dict(path=rel, bytes=st.st_size, mtime_utc=datetime.datetime.fromtimestamp(st.st_mtime, datetime.timezone.utc).strftime('%Y-%m-%d %H:%M:%S'),
                         ext=ext, kind=KIND.get(ext, 'other'), sha256=sha(p)))
by = collections.defaultdict(list)
for r in rows: by[r['sha256']].append(r['path'])
for r in rows:
    g = by[r['sha256']]; r['dup_group_size'] = len(g)
    r['same_content_as'] = ';'.join(x for x in g if x != r['path'])[:300]
os.makedirs(OUT, exist_ok=True)
with open(os.path.join(OUT, 'FULL_SOURCE_INVENTORY.csv'), 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0].keys())); w.writeheader(); w.writerows(rows)
# FILES vs FILES1
fm = {r['path'].split('/', 1)[1]: r for r in rows if r['path'].startswith('FILES/')}
f1 = {r['path'].split('/', 1)[1]: r for r in rows if r['path'].startswith('FILES1/')}
cmp = []
for k in sorted(set(fm) | set(f1)):
    a, b = fm.get(k), f1.get(k)
    st = 'only_FILES' if not b else 'only_FILES1' if not a else 'identical' if a['sha256'] == b['sha256'] else 'DIFFERENT'
    cmp.append(dict(file=k, status=st, bytes_FILES=a and a['bytes'], bytes_FILES1=b and b['bytes'], mtime_FILES=a and a['mtime_utc'], mtime_FILES1=b and b['mtime_utc']))
with open(os.path.join(OUT, 'FILES_vs_FILES1.csv'), 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.DictWriter(f, fieldnames=list(cmp[0].keys())); w.writeheader(); w.writerows(cmp)
# integrity vs previous inventory (artifacts/legacy-analysis/00_SOURCE_INVENTORY.csv)
prev = {}
pp = os.path.join(ROOT, 'artifacts', 'legacy-analysis', '00_SOURCE_INVENTORY.csv')
if os.path.exists(pp):
    for r in csv.DictReader(open(pp, encoding='utf-8-sig')): prev[r['source_path'].replace('\\', '/')] = r['sha256']
cur = {r['path']: r['sha256'] for r in rows}
integ = dict(previous_files=len(prev), current_files=len(cur), changed=[k for k in prev if k in cur and prev[k] != cur[k]],
             missing=[k for k in prev if k not in cur], new=[k for k in cur if k not in prev])
summ = dict(files=len(rows), total_bytes=sum(r['bytes'] for r in rows), by_kind=collections.Counter(r['kind'] for r in rows),
            duplicate_groups=sum(1 for v in by.values() if len(v) > 1), files_in_duplicate_groups=sum(len(v) for v in by.values() if len(v) > 1),
            FILES_vs_FILES1=collections.Counter(c['status'] for c in cmp), integrity_vs_previous_inventory=integ,
            newest_mtime=max(r['mtime_utc'] for r in rows), oldest_mtime=min(r['mtime_utc'] for r in rows))
json.dump(summ, open(os.path.join(OUT, 'INVENTORY_SUMMARY.json'), 'w'), indent=1, ensure_ascii=False, default=dict)
print(json.dumps(summ, indent=1, ensure_ascii=False, default=dict)[:3000])
