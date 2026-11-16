import os, re
exec(open('D:/pimakina/tools/cmp3.py', encoding='utf-8').read().split('A, B = {}, {}')[0])
for name in ('a04T', 'plc2026'):
    t = load(T + '/cmp/' + name + '.cxt')
    rs = list(rung_iter(t))
    print(name, len(rs), rs[1][0], rs[1][1], repr(rs[1][2][:300]))
    n = sum(1 for r in rs if (parse_old if name == 'a04T' else parse_new)(r[2])[1])
    print(' with logic', n)
