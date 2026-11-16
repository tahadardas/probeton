import json, os
s = json.load(open(os.environ['TEMP'] + '/cmpout/_all_symbols.json'))['plc2026']
want = ['ISYSOK', 'IOTOMOD', 'SEMIOTO', 'MURTBASB', 'MURTBEKB', 'MSYS1KV', 'PANEL_MODU', 'PANEL_OK', 'MONSART', 'MURTBAS', 'MURTBEK', 'MPLCBAS', 'MURTSON', 'IMANMOD', 'P_On']
for n in want:
    for x in s:
        if x['name'] == n: print(n, x['address'], x['comment'][:60])
al = [x['name'] for x in s if x['address'] == next((y['address'] for y in s if y['name'] == 'MSYS1KV'), None)]
print('aliases of MSYS1KV address', al)
