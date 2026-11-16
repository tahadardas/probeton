#!/usr/bin/env python3
"""Offline comparison of the four exported CXT ladders (read-only). Outputs to analysis-output/04-plc-ladder and 07-mixer-safety."""
import csv, re, os, difflib, hashlib
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
A = os.path.join(ROOT, 'artifacts', 'plc-analysis'); X = os.path.join(ROOT, 'PLC_Exports')
O4 = os.path.join(ROOT, 'analysis-output', '04-plc-ladder'); O7 = os.path.join(ROOT, 'analysis-output', '07-mixer-safety')
V = ['PI150-01T', 'PI150-02T', 'PI150-03T', 'PI150-04T']
lad = {v: list(csv.DictReader(open(os.path.join(A, f'ladder_{v}.csv'), encoding='utf-8-sig'))) for v in V}
def has(txt, tok): return re.search(r'(?<![\w.])' + re.escape(tok) + r'(?![\w.])', txt) is not None
def rungs(v, tok): return [r['Rung'] for r in lad[v] if has(r['Mnemonics'], tok)]
sha = {v: hashlib.sha256(open(os.path.join(X, v + '.cxp.cxt'), 'rb').read()).hexdigest() for v in V}
# --- evidence matrix
tokens = [('156.00..156.06 (simulated door-feedback state bits)', ['156.00','156.01','156.02','156.03','156.04','156.05','156.06']),
          ('TIM0050 #50 (5.0 s after open command)', ['TIM 0050','T0050']), ('TIM0051 #50 (5.0 s after close command)', ['TIM 0051','T0051']),
          ('IMX1ON = real input OR 156.03', None), ('IMX1OF = real input OR 156.06', None),
          ('91.00', ['91.00']), ('191.00', ['191.00']), ('96.00', ['96.00']), ('96.01', ['96.01']), ('196.00', ['196.00']), ('196.01', ['196.01']),
          ('MIXER (216.03 subroutine bit)', ['MIXER']), ('MIXERON (86.03)', ['MIXERON']), ('MIXEROFF (86.06)', ['MIXEROFF']),
          ('MMIXSTR/MMIXSTP/MMIXRES (D589/D590/D585) referenced by ladder', ['MMIXSTR','MMIXSTP','MMIXRES']),
          ('MMIX1STR/MMIX1STP (123.04/123.05)', ['MMIX1STR','MMIX1STP']), ('IMX1SEC', ['IMX1SEC']), ('IKAM1SN', ['IKAM1SN']), ('MMIX1AC', ['MMIX1AC']), ('MMIX1CL', ['MMIX1CL']),
          ('QMX1AC', ['QMX1AC']), ('QMX1KP', ['QMX1KP'])]
rows = []
for label, toks in tokens:
    row = {'item': label}
    for v in V:
        if toks is None:
            pat = 'OR 156.03' if 'IMX1ON' in label else 'OR 156.06'
            row[v] = 'present' if any(pat in r['Mnemonics'] and ('IMX1ON' if 'IMX1ON' in label else 'IMX1OF') in r['Mnemonics'] for r in lad[v]) else 'absent'
        else:
            rs = sorted({int(x) for t in toks for x in rungs(v, t)})
            row[v] = f'{len(rs)} rungs' + (f' ({",".join(map(str, rs[:8]))}{"..." if len(rs) > 8 else ""})' if rs else '')
    rows.append(row)
forced = {v: [r['Rung'] for r in lad[v] if re.search(r'\b(OR|AND)\s+P_On\b', r['Mnemonics']) and r['Section'] == 'MAIN'] for v in V}
rows.append({'item': 'rungs with OR/AND P_On (forced-true) in MAIN', **{v: f'{len(forced[v])}: ' + ','.join(forced[v]) for v in V}})
rows.append({'item': 'CXT sha256 (first 16)', **{v: sha[v][:16] for v in V}})
os.makedirs(O7, exist_ok=True); os.makedirs(O4, exist_ok=True)
with open(os.path.join(O7, 'MIXER_DISABLE_EVIDENCE_MATRIX.csv'), 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.DictWriter(f, fieldnames=['item'] + V); w.writeheader(); w.writerows(rows)
# --- ladder diffs
def seq(v): return [r['Mnemonics'].strip() for r in lad[v] if r['Section'] == 'MAIN']
summ = []
for a, b in zip(V, V[1:]):
    A_, B_ = seq(a), seq(b); sm = difflib.SequenceMatcher(None, A_, B_, autojunk=False)
    out = [f'# {a} -> {b}  similarity={sm.ratio():.4f}  MAIN rungs {len(A_)} vs {len(B_)}  (CXT sha256 {sha[a][:12]} / {sha[b][:12]})']
    nchg = 0
    for tag, i1, i2, j1, j2 in sm.get_opcodes():
        if tag == 'equal': continue
        nchg += 1; out.append(f'-- {tag}  {a}[{i1}:{i2}]  {b}[{j1}:{j2}]')
        out += ['   < ' + x[:400] for x in A_[i1:i2]] + ['   > ' + x[:400] for x in B_[j1:j2]]
    open(os.path.join(O4, f'LADDER_DIFF_{a[-3:]}_to_{b[-3:]}.txt'), 'w', encoding='utf-8').write('\n'.join(out))
    summ.append(dict(pair=f'{a}->{b}', similarity=round(sm.ratio(), 4), main_rungs_a=len(A_), main_rungs_b=len(B_), change_blocks=nchg))
with open(os.path.join(O4, 'CXP_COMPARISON.csv'), 'w', newline='', encoding='utf-8-sig') as f:
    w = csv.DictWriter(f, fieldnames=list(summ[0].keys())); w.writeheader(); w.writerows(summ)
for r in rows: print(r)
print(summ)
