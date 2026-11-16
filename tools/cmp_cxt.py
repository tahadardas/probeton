import re, sys, json, os, difflib
T = os.environ['TEMP']
s = json.load(open(T + '/cmpout/_all_symbols.json'))
a = {x['name']: x for x in s['a04T']}; b = {x['name']: x for x in s['plc2026']}
print('only in 04T file:', [(n, a[n]['address']) for n in a if n not in b])
print('only in live PLC file:', [(n, b[n]['address']) for n in b if n not in a])
ch = [(n, a[n]['address'], a[n]['comment'][:30], b[n]['comment'][:30]) for n in a if n in b and a[n]['comment'] != b[n]['comment']]
print('comment diffs', len(ch), ch[:5])
def load(p):
    return open(p, encoding='cp1254', errors='replace').read()
tb = load(T + '/cmp/plc2026.cxt')
i = tb.find('SecName:="MAIN"')
print('---- sample of rung format'); print(tb[i:i + 700])
