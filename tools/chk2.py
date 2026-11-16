import json
c = json.load(open('D:/pimakina/src/Propeton.Infrastructure/Plc/plc_tag_catalog.json', encoding='utf-8'))
items = c.get('tags', c) if isinstance(c, dict) else c
names = {x['n']: x for x in (items.values() if isinstance(items, dict) else items)} if not isinstance(items, dict) or 'n' in next(iter(items.values()), {}) else items
for n in ['ISYSOK', 'IOTOMOD', 'SEMIOTO', 'MSYS1KV']:
    print(n, names.get(n))
