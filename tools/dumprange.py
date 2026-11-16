import re, os, sys
T = os.environ['TEMP']
t = open(T + '/cmp/plc2026.cxt', encoding='cp1254', errors='replace').read()
pats = sys.argv[1].split(',')
for m in re.finditer(r'SecName:="([^"]*)";(.*?)(?=SecName:=|\Z)', t, re.S):
    sec = m.group(1)
    parts = re.split(r'\n\s*R\[(\d+)\]:=', m.group(2))
    for k in range(1, len(parts), 2):
        body = parts[k + 1]
        ins = []
        for e in re.findall(r'^\s*\[\d+\]:="([^"]*)"', body, re.M):
            tk = e.split('\x11')
            i = next((j for j, x in enumerate(tk) if not re.fullmatch(r'\d*', x)), None)
            if i is not None: ins.append(' '.join(tk[i:-1]))
        txt = ' ; '.join(ins)
        if sec=="MAIN" and int(parts[k])>=int(pats[0]) and int(parts[k])<=int(pats[1]):
            com = re.search(r'Com:="([^"]*)"', body)
            print(f'[{sec} #{parts[k]}] {com.group(1) if com else ""}\n    {txt[:600]}')
