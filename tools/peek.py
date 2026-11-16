import os
T = os.environ['TEMP']
t = open(T + '/cmp/a04T.cxt', encoding='cp1254', errors='replace').read()
i = t.find('SecName:="MAIN"')
print(t[i:i + 1500])
