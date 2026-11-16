import re, os, difflib, csv
T = os.environ['TEMP']
def load(p): return open(p, encoding='cp1254', errors='replace').read()
def norm(s): return re.sub(r'[^\x20-\x7e]|ï¿½', '', re.sub(r'[#\s0]', '', s))
NOISE = {'OUTTR','LDTR','ORLD','ANDLD','ORTR','ANDTR'}
def rung_iter(t):
    for m in re.finditer(r'SecName:="([^"]*)";(.*?)(?=SecName:=|\Z)', t, re.S):
        sec = m.group(1)
        parts = re.split(r'\n\s*R\[(\d+)\]:=', m.group(2))
        for k in range(1, len(parts), 2):
            yield sec, int(parts[k]), parts[k + 1]
def parse_old(body):  # mnemonic SL text
    sl = re.search(r'SL:=(.*)', body, re.S)
    com = re.search(r'Com:="([^"]*)"', body)
    ins = []
    if sl:
        for ln in sl.group(1).splitlines():
            ln = ln.strip()
            if ln.startswith('AtchCmts'): break
            if not ln or ln.startswith('$?St') or ln.startswith("'") or ln.startswith('SL:='): continue
            ins.append(norm(ln))
    return (com.group(1) if com else ''), ins
def parse_new(body):
    com = re.search(r'Com:="([^"]*)"', body)
    ins = []
    for e in re.findall(r'^\s*\[\d+\]:="([^"]*)"', body, re.M):
        tk = e.split('\x11')
        k = next((i for i, x in enumerate(tk) if not re.fullmatch(r'\d*', x)), None)
        if k is None: continue
        ins.append(norm(''.join(tk[k:-1])))
    return (com.group(1) if com else ''), ins
A, B = {}, {}
for sec, i, body in rung_iter(load(T + '/cmp/a04T.cxt')):
    c, ins = parse_old(body)
    ins = [x for x in ins if x not in NOISE and x != '"";']
    if ins: A.setdefault(sec, []).append((i, c, ins))
for sec, i, body in rung_iter(load(T + '/cmp/plc2026.cxt')):
    c, ins = parse_new(body)
    ins = [x for x in ins if x not in NOISE and x != '"";']
    if ins: B.setdefault(sec, []).append((i, c, ins))
rows = []
for sec in B:
    a = A.get(sec, []); b = B[sec]
    print(sec, 'logic rungs 04T', len(a), 'live', len(b))
    sa = ['|'.join(x[2]) for x in a]; sb = ['|'.join(x[2]) for x in b]
    for tag, i1, i2, j1, j2 in difflib.SequenceMatcher(None, sa, sb, autojunk=False).get_opcodes():
        if tag == 'equal': continue
        rows.append((sec, tag, [x[0] for x in a[i1:i2]][:6], [x[0] for x in b[j1:j2]][:6],
                     ' // '.join(','.join(x[2])[:160] for x in a[i1:i2][:3]), ' // '.join(','.join(x[2])[:160] for x in b[j1:j2][:3]),
                     ' | '.join(x[1] for x in b[j1:j2][:3] or a[i1:i2][:3])))
print('differing blocks', len(rows))
os.makedirs('D:/pimakina/artifacts/plc-compare', exist_ok=True)
with open('D:/pimakina/artifacts/plc-compare/ladder_diff_04T_vs_live.csv', 'w', encoding='utf-8-sig', newline='') as f:
    w = csv.writer(f); w.writerow(['section', 'op', 'rungs_04T', 'rungs_live', 'in_04T', 'in_live', 'comment']); w.writerows(rows)
for r in rows[:60]: print(r[0], r[1], r[2], '->', r[3], '\n  04T :', r[4][:230], '\n  live:', r[5][:230], '\n  cmt :', r[6][:70])
