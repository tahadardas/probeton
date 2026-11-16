#!/usr/bin/env python3
"""Field-level diff FILES/ vs FILES1/ (read-only). Output: analysis-output/03-dbf-data/FILES_FILES1_FIELD_DIFF.csv"""
import sys, os, csv
sys.path.insert(0, os.path.expanduser('~/tools_env'))
from dbfread import DBF
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
A = os.path.join(ROOT, 'Probeton', 'FILES'); B = os.path.join(ROOT, 'Probeton', 'FILES1')
OUT = os.path.join(ROOT, 'analysis-output', '03-dbf-data'); os.makedirs(OUT, exist_ok=True)
def load(p):
    t = DBF(p, encoding='cp1254', raw=False, ignore_missing_memofile=True, char_decode_errors='replace', load=True)
    return t
rows = []
for n in sorted(os.listdir(A)):
    if not n.lower().endswith('.dbf'): continue
    pb = os.path.join(B, n)
    if not os.path.exists(pb): continue
    if open(os.path.join(A, n), 'rb').read() == open(pb, 'rb').read(): continue
    try:
        ta, tb = load(os.path.join(A, n)), load(pb)
    except Exception as e:
        rows.append(dict(table=n, record='', field='', FILES=f'ERR {e}', FILES1='')); continue
    ra, rb = list(ta.records), list(tb.records)
    rows.append(dict(table=n, record='#count', field='', FILES=len(ra), FILES1=len(rb)))
    if len(ra) > 3000 or len(rb) > 3000: continue
    for i in range(min(len(ra), len(rb))):
        for k in ta.field_names:
            if k in tb.field_names and ra[i][k] != rb[i][k]:
                rows.append(dict(table=n, record=i + 1, field=k, FILES=str(ra[i][k])[:80], FILES1=str(rb[i][k])[:80]))
with open(os.path.join(OUT, 'FILES_FILES1_FIELD_DIFF.csv'), 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.DictWriter(f, fieldnames=['table', 'record', 'field', 'FILES', 'FILES1']); w.writeheader(); w.writerows(rows)
import collections
c = collections.Counter(r['table'] for r in rows if r['record'] != '#count')
print(len(rows), dict(c))
