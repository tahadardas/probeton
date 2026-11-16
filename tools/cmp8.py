import re, os, json, difflib, csv
T = os.environ['TEMP']
def load(p): return open(p, encoding='cp1254', errors='replace').read()
syms = json.load(open(T + '/cmpout/_all_symbols.json'))
amap = {}
for k in ('a04T', 'plc2026'):
    for s in syms[k]:
        if s['name']: amap.setdefault(s['name'], s['address'])
def canon(tok):
    tok = re.sub(r'[^\x20-\x7e]|ï¿½', '', tok)
    pre = ''
    if tok.startswith('#') or tok.startswith('&'): pre, tok = tok[0], tok[1:]
    m = re.match(r'^(.*?)(\*?)$', tok)
    a = amap.get(tok)
    if a: return pre + '@' + a
    return pre + tok
def toks_old(ln):
    return [canon(x) for x in ln.split()]
def toks_new(parts):
    return [canon(x) for x in parts]
NOISE = {'OUTTR', 'LDTR', 'ORLD', 'ANDLD'}
def rung_iter(t):
    for m in re.finditer(r'SecName:="([^"]*)";(.*?)(?=SecName:=|\Z)', t, re.S):
        parts = re.split(r'\n\s*R\[(\d+)\]:=', m.group(2))
        for k in range(1, len(parts), 2): yield m.group(1), int(parts[k]), parts[k + 1]
def parse_old(body):
    sl = re.search(r'SL:=(.*)', body, re.S); com = re.search(r'Com:="([^"]*)"', body); ins = []
    if sl:
        for ln in sl.group(1).splitlines():
            ln = ln.strip()
            if ln.startswith('AtchCmts'): break
            if not ln or ln.startswith('$?St') or ln.startswith("'") or ln.startswith('SL:=') or ln == '"";': continue
            t = toks_old(ln)
            if t and t[0] not in NOISE and not (len(t) == 1 and t[0] in NOISE): ins.append(' '.join(t))
    return (com.group(1) if com else ''), ins
def parse_new(body):
    com = re.search(r'Com:="([^"]*)"', body); ins = []
    for e in re.findall(r'^\s*\[\d+\]:="([^"]*)"', body, re.M):
        tk = e.split('\x11')
        k = next((i for i, x in enumerate(tk) if not re.fullmatch(r'\d*', x)), None)
        if k is None: continue
        t = toks_new(tk[k:-1])
        if t and t[0] not in NOISE: ins.append(' '.join(t))
    return (com.group(1) if com else ''), ins
A, B = {}, {}
for sec, i, body in rung_iter(load(T + '/cmp/a04T.cxt')):
    c, ins = parse_old(body)
    if ins: A.setdefault(sec, []).append((i, c, ins))
for sec, i, body in rung_iter(load(T + '/cmp/plc2026.cxt')):
    c, ins = parse_new(body)
    if ins: B.setdefault(sec, []).append((i, c, ins))
def zn(x): return re.sub(r'(?<![0-9A-Fa-f@.])0+(?=[0-9A-Fa-f])', '', x)
rows = []
for sec in B:
    a = A.get(sec, []); b = B[sec]
    sa = ['|'.join(zn(x) for x in r[2]) for r in a]; sb = ['|'.join(zn(x) for x in r[2]) for r in b]
    for tag, i1, i2, j1, j2 in difflib.SequenceMatcher(None, sa, sb, autojunk=False).get_opcodes():
        if tag == 'equal': continue
        for x, y in zip(a[i1:i2] or [None], b[j1:j2] or [None]):
            xs = set(zn(q) for q in (x[2] if x else [])); ys = set(zn(q) for q in (y[2] if y else []))
            xs = {q for q in xs if not re.fullmatch(r'(LD|OUT|AND|OR|ANDNOT|LDNOT) TR\d*', q)}; ys = {q for q in ys if not re.fullmatch(r'(LD|OUT|AND|OR|ANDNOT|LDNOT) TR\d*', q)}
            if xs == ys: continue
            rows.append((sec, x[0] if x else '', y[0] if y else '', (y or x)[1], sorted(xs - ys)[:8], sorted(ys - xs)[:8]))
print('real address-level diffs:', len(rows))
os.makedirs('D:/pimakina/artifacts/plc-compare', exist_ok=True)
with open('D:/pimakina/artifacts/plc-compare/ladder_diff_addr_level.csv', 'w', encoding='utf-8-sig', newline='') as f:
    w = csv.writer(f); w.writerow(['section', 'rung_04T', 'rung_live', 'comment', 'only_in_04T', 'only_in_live']); w.writerows(rows)
for r in rows[:40]: print(r)
