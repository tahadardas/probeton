import json
c = json.load(open('D:/pimakina/src/Propeton.Infrastructure/Plc/plc_tag_catalog.json', encoding='utf-8'))
items = c if isinstance(c, list) else c.get('tags', c)
print(type(c), len(items))
if isinstance(items, dict): items = [dict(name=k, **v) if isinstance(v, dict) else dict(name=k, v=v) for k, v in items.items()]
print(items[0])
for n in ['ISYSOK', 'IOTOMOD', 'SEMIOTO', 'IMANMOD', 'MSYS1KV', 'PANEL_OK', 'PANEL_MODU', 'P_On', 'MURTBASB']:
    print(n, [x for x in items if x.get('name') == n][:1])
