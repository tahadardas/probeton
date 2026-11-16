from dbfread import DBF
import re
for t in ('SYSBIT', 'SYSREG'):
    tb = DBF('D:/pimakina/Probeton/FILES/%s.DBF' % t, encoding='cp1254', ignore_missing_memofile=True)
    for r in tb:
        s = ' '.join(str(v) for v in dict(r).values())
        if re.search(r'RES|BASTAN|YENIDEN|RESTART|MCMPRES|MGENRES', s, re.I) and not re.search(r'RESIM', s, re.I):
            print(t, {k: v for k, v in dict(r).items() if v not in (None, '', False, 0)})
