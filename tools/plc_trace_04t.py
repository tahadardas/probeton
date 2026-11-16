#!/usr/bin/env python3
"""Offline ladder/xref extractor for the READONLY PI150-04T CXT (the only PLC reference). Never touches a PLC.
Usage: python3 -I plc_trace_04t.py <04T.cxt> <plc_tag_catalog.json> <out_model.json>"""
import sys, re, json, hashlib, collections
cxt, catf, outf = sys.argv[1:4]
raw = open(cxt, 'rb').read(); sha = hashlib.sha256(raw).hexdigest()
L = raw.decode('cp1254', errors='replace').replace('\r', '').split('\n')
SENT = re.compile(r'^\$\?St\$Bk\?_#\[\d+\]$')
cat = json.load(open(catf, encoding='utf-8'))
assert cat['source_sha256'] == sha, 'catalog was not generated from this CXT'
tags = {t['n']: t for t in cat['tags']}
# ---- rungs
rungs, sec, i = [], None, 0
while i < len(L):
    s = L[i].strip()
    m = re.match(r'SecName:="(.*)";', s)
    if m: sec = m[1]
    m = re.match(r'R\[(\d+)\]:=$', s)
    if m and sec:
        n = int(m[1]); com = ''; ins = []; j = i + 1; depth = 0; in_sl = False; sl_sent = 0
        while j < len(L):
            t = L[j].strip()
            if t.startswith('Com:='):
                v = t[5:]
                if v.startswith('"') and v.endswith('";'): com = v[1:-2]
                else:  # multi-line comment between sentinels
                    j += 1; parts = []
                    while not (SENT.match(L[j].strip()) or L[j].rstrip().endswith('$?St$Bk?_#[')) and j < len(L):
                        parts.append(L[j].strip()); j += 1
                    # last line may carry the closing sentinel
                    com = ' '.join(parts)
                    while j < len(L) and 'Flags:=' not in L[j]:
                        k = re.sub(r'\$\?St\$Bk\?_#\[\d+\]', '', L[j]).strip()
                        if k: com += ' ' + k
                        j += 1
                    j -= 1
            elif t == 'SL:=':
                j += 1; sl_sent = 0
                while j < len(L):
                    u = L[j].strip()
                    if SENT.match(u):
                        sl_sent += 1
                        if sl_sent == 2: break
                    elif not u.startswith("'") and u: ins.append(u)
                    j += 1
            elif t.startswith('AtchCmts:='):
                break
            j += 1
        rungs.append({'sec': sec, 'n': n, 'com': com.strip(), 'ins': ins}); i = j
    i += 1
# ---- operand model
BITW = {'OUT', 'OUTNOT', 'SET', 'RSET', 'DIFU', 'DIFD', 'KEEP'}
BITR = {'LD', 'LDNOT', 'AND', 'ANDNOT', 'OR', 'ORNOT'}
WORDW_LAST = {'MOV', 'MVN', 'MOVL', 'ANDW', 'ORW', 'XORW', 'XNRW', 'BIN', 'BCD', 'COM', '+', '-', '*', '/', '+C', '-C', '+B', '-B', '*B', '/B', '+L', '-L', 'ASL', 'ASR', 'ROL', 'ROR', 'NEG', 'INC', 'DEC', 'SNXT'}
ADDR = re.compile(r'^([A-Z]*)(\d+)(?:\.(\d{1,2}))?$')
def resolve(op):
    """-> (kind, area, word, bit, symbol) or None for constants"""
    if op.startswith('#') or op.startswith('&') or op.startswith('+') and op[1:].isdigit(): return None
    if op in tags:
        t = tags[op]; return (t['ar'], t['w'], t['b'], op)
    m = ADDR.match(op)
    if m:
        pre, w, b = m[1], int(m[2]), int(m[3]) if m[3] else -1
        area = {'': 'CIO', 'D': 'D', 'H': 'HR', 'A': 'A', 'W': 'W', 'T': 'T', 'C': 'C'}.get(pre)
        if area is None: return None
        return (area, w, b, None)
    return None
byaddr = collections.defaultdict(list)
for t in cat['tags']: byaddr[(t['ar'], t['w'])].append(t['n'])
def op_of(line):
    p = line.split()
    code = re.sub(r'\(\d+\)', '', p[0])
    return code, p[0], p[1:]
refs = collections.defaultdict(lambda: {'read': [], 'write': [], 'ref': []})
def add(key, role, sec, n, line): refs[key][role].append([sec, n, line])
unknown = collections.Counter()
for r in rungs:
    for line in r['ins']:
        code, full, ops = op_of(line)
        if code in BITR or code in BITW or code in ('TIM', 'TIMH', 'CNT', 'CNTR', 'CMP', 'CPS', 'TST', 'TSTN', 'TMHH'):
            pass
        if code in BITR and ops:
            x = resolve(ops[0]); 
            if x: add((x[0], x[1], x[2]), 'read', r['sec'], r['n'], line)
        elif code in BITW and ops:
            x = resolve(ops[0]); 
            if x: add((x[0], x[1], x[2]), 'write', r['sec'], r['n'], line)
        elif code in ('TIM', 'TIMH', 'CNT', 'CNTR'):
            if ops: add(('T' if code.startswith('TIM') else 'C', int(ops[0]) if ops[0].isdigit() else -1, -1), 'write', r['sec'], r['n'], line)
        elif code == 'BSET' and len(ops) == 3:
            a, b = resolve(ops[1]), resolve(ops[2])
            if a and b and a[0] == b[0] == 'D' or (a and b and a[0] == b[0]):
                for w in range(a[1], b[1] + 1): add((a[0], w, -1), 'write', r['sec'], r['n'], line)
        elif code == 'XFER' and len(ops) == 3:
            cnt = ops[0].lstrip('#&'); a = resolve(ops[1]); d = resolve(ops[2])
            if cnt.isdigit() and d:
                for w in range(d[1], d[1] + int(cnt)): add((d[0], w, -1), 'write', r['sec'], r['n'], line)
            if cnt.isdigit() and a:
                for w in range(a[1], a[1] + int(cnt)): add((a[0], w, -1), 'read', r['sec'], r['n'], line)
        elif code in WORDW_LAST and ops:
            for o in ops[:-1]:
                x = resolve(o)
                if x: add((x[0], x[1], x[2]), 'read', r['sec'], r['n'], line)
            x = resolve(ops[-1])
            if x: add((x[0], x[1], x[2]), 'write', r['sec'], r['n'], line)
        else:
            for o in ops:
                x = resolve(o)
                if x: add((x[0], x[1], x[2]), 'ref', r['sec'], r['n'], line)
            if code not in ('CMP', 'CPS', 'TST', 'TSTN', 'END', 'NOP', 'IL', 'ILC', 'JMP', 'JME', 'SBN', 'RET', 'SBS', 'MCRO'): unknown[code] += 1
xref = {}
for k, v in refs.items():
    xref['%s:%d:%d' % k] = v
json.dump({'source_sha256': sha, 'rungs': rungs, 'xref': xref, 'unclassified_opcodes': dict(unknown)},
          open(outf, 'w', encoding='utf-8'), ensure_ascii=False)
secs = collections.Counter(r['sec'] for r in rungs)
print('rungs', len(rungs), dict(secs), 'xref keys', len(xref), 'unclassified', dict(unknown))
