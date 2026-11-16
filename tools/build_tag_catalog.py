#!/usr/bin/env python3
"""Build src/Propeton.Infrastructure/Plc/plc_tag_catalog.json from CXT symbols (PI150-01T) + legacy cross-check. Offline."""
import csv,json,re,sys
from pathlib import Path
plc=Path(sys.argv[1]);out=Path(sys.argv[2])
syms=json.load(open(plc/'_all_symbols.json'))
base=syms['PI150-01T']
legacy={}
for r in csv.DictReader(open(plc/'04_TAGS_vs_CXT.csv',encoding='utf-8-sig')):
    n=r['Nickname']
    if n and r['Kind']=='SYSBIT' and n not in legacy:
        legacy[n]=dict(table=r['Kind'],rec=int(r['RecordNumber']),adr=r['ADR_raw'],om=r['OM_ADR'],bit=r['OM_BITNUM'],ok=r['Hypothesis_matches'])
tags=[]
for s in base:
    if not s['name']:continue
    m=re.match(r'^([A-Za-z]*)(\d+)(?:\.(\d+))?$',s['address'])
    if not m:continue
    area=m.group(1) or 'CIO'
    t=dict(n=s['name'],a=s['address'],ar=area,w=int(m.group(2)),b=int(m.group(3)) if m.group(3) is not None else -1,t=s['type'],c=re.sub(r'\$\?St\$Bk\?_#\[\d+\]','',s['comment']).strip().strip('"').strip()[:120],s=s['scope'],e='CXT')
    l=legacy.get(s['name'].upper())
    if l:
        t['e']='CXT+LEGACY_MATCH' if l['ok']=='match' else 'CXT+LEGACY_NAME_ADDRESS_DIFFERS'
        t['l']=f"SYSBIT#{l['rec']} ADR={l['adr']} OM={l['om']}/{l['bit']}"
    if t['c'].upper().startswith('M TO PLC'):t['d']='M2P'
    tags.append(t)
doc=dict(source='PLC_Exports/PI150-01T.cxp.cxt',note='Symbols read offline from CX-Programmer export. Evidence level per tag. No tag is approved for writing.',controller='CJ1M CPU12',tags=tags)
out.write_text(json.dumps(doc,ensure_ascii=False,separators=(',',':')),encoding='utf-8')
print(len(tags),out.stat().st_size)
