import re, os, difflib, csv
T = os.environ['TEMP']
def load(p): return open(p, encoding='cp1254', errors='replace').read()
def sections(t):
    out = {}
    for m in re.finditer(r'SecName:="([^"]*)";(.*?)(?=SecName:=|\Z)', t, re.S):
        rungs = []
        for r in re.finditer(r'R\[(\d+)\]:=\s*BEGIN(.*?)\n\s*END;\s*(?=R\[\d+\]:=|\Z|\n\s*END;)', m.group(2), re.S):
            body = r.group(2)
            ins = re.findall(r'^\s*\[\d+\]:="([^"]*)"', body, re.M)
            if ins:
                com = re.search(r'Com:="([^"]*)"', body)
                rungs.append((int(r.group(1)), com.group(1) if com else '', tuple(ins)))
        out[m.group(1)] = rungs
    return out
A = sections(load(T + '/cmp/a04T.cxt')); B = sections(load(T + '/cmp/plc2026.cxt'))
rows = []
for sec in B:
    a = A.get(sec, []); b = B[sec]
    print(sec, 'rungs with logic: 04T', len(a), 'live', len(b))
    sa = ['|'.join(x[2]) for x in a]; sb = ['|'.join(x[2]) for x in b]
    sm = difflib.SequenceMatcher(None, sa, sb, autojunk=False)
    for tag, i1, i2, j1, j2 in sm.get_opcodes():
        if tag == 'equal': continue
        rows.append((sec, tag, f'{a[i1][0] if i1 < len(a) else ""}-{a[i2-1][0] if i2 > i1 else ""}', f'{b[j1][0] if j1 < len(b) else ""}-{b[j2-1][0] if j2 > j1 else ""}',
                     ' || '.join(('; '.join(x[2]))[:400] for x in a[i1:i2][:3]), ' || '.join(('; '.join(x[2]))[:400] for x in b[j1:j2][:3]),
                     ' | '.join(x[1] for x in b[j1:j2][:3])))
print('differing blocks:', len(rows))
os.makedirs('D:/pimakina/artifacts/plc-compare', exist_ok=True)
with open('D:/pimakina/artifacts/plc-compare/ladder_diff_04T_vs_live.csv', 'w', encoding='utf-8-sig', newline='') as f:
    w = csv.writer(f); w.writerow(['section', 'op', 'rungs_04T', 'rungs_live', 'in_04T', 'in_live', 'live_comment']); w.writerows(rows)
for r in rows[:25]: print(r[0], r[1], r[2], '->', r[3], '\n   04T :', r[4][:200], '\n   live:', r[5][:200], '\n   cmt :', r[6][:80])
