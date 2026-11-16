from dbfread import DBF
import re, csv
words = sorted({208 + i for i in range(0, 12)} | set(range(212, 228)) | {232, 233, 234, 235, 236, 240, 241, 242, 243, 262, 263, 264, 265, 266, 267, 268, 269, 271, 220, 221, 222, 223, 224, 225, 226, 227})
sr = {}
for r in DBF('D:/pimakina/Probeton/FILES/SYSREG.DBF', encoding='cp1254', ignore_missing_memofile=True):
    sr[r['OM_RNO']] = r
pr = list(DBF('D:/pimakina/Probeton/FILES/PARECORD.DBF', encoding='cp1254', ignore_missing_memofile=True))
print('PARECORD sample', dict(pr[0]))
print('SYSREG fields sample 208', {k: v for k, v in dict(sr[208]).items() if v not in (None, '')})
print('---- words')
for w in words:
    r = sr.get(w)
    if r: print(w, r['NICKNAME'], '|', r['ACIKLAMA'][:45], '|', r['ECIKLAMA'][:50], '| TUR', r['TUR'], 'PAR', r['PARAMETRE'], 'DEGER', r['DEGER'], 'HR', r['HRKOD1'], r['HRKOD2'])
    else: print(w, 'no SYSREG row')
print('---- PARECORD rows with Sure/time')
for r in pr:
    if re.search(r'S[uü]re|Time|sn', str(r['ACIKLAMA']) + str(r.get('ECIKLAMA', '')), re.I): print(r['RNO'], r['NICKNAME'], r['ADR'], r['ACIKLAMA'][:40], r['DEGER'], r['TUR'])
