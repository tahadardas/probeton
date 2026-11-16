import csv, re
rows = list(csv.reader(open('D:/pimakina/artifacts/plc-compare/ladder_diff_04T_vs_live.csv', encoding='utf-8-sig')))[1:]
out = []
for sec, op, ra, rb, a, b, cmt in rows:
    A = a.split(' // '); B = b.split(' // ')
    for x, y in zip(A, B):
        xs = x.split(','); ys = y.split(',')
        da = [t for t in xs if t not in ys]; db = [t for t in ys if t not in xs]
        if da or db: out.append((sec, ra, rb, da[:6], db[:6], cmt[:40]))
print(len(rows), 'blocks;', len(out), 'rung diffs')
seen = set()
for o in out:
    key = (tuple(o[3]), tuple(o[4]))
    # skip pure renames SU->SU1, KT->KT1
    flat = ''.join(o[3]) + '|' + ''.join(o[4])
    print(o[0], o[1], '04T-only:', o[3], ' live-only:', o[4], '#', o[5])
