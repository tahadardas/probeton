#!/usr/bin/env python3
"""Read-only parser of CX-Programmer .cxt text exports: PLC config, symbols, sections/rungs. No PLC access."""
import re,sys,csv,json
from pathlib import Path
src=Path(sys.argv[1]);out=Path(sys.argv[2]);out.mkdir(parents=True,exist_ok=True)
res={}
for f in sorted(src.glob('*.cxt')):
    t=f.read_bytes().decode('cp1254',errors='replace')
    key=f.name.split('.')[0]
    cfg=re.search(r'Config:="([^"]*)"',t);cfg=cfg.group(1) if cfg else ''
    syms=[]
    for idx,m in enumerate(re.finditer(r'VariableList:=\s*BEGIN_LIST_\S+\s*(.*?)END_LIST_',t,re.S)):
        scope='GLOBAL' if idx==0 else 'PRG'
        cur=None
        for ln in m.group(1).splitlines():
            mm=re.match(r'^\s*([^,\s]*),([A-Za-z]*\d+(?:\.\d+)?),([A-Z0-9_]+),([^,]*),(.*)$',ln)
            if mm:
                com=mm.group(5).rstrip()
                if com.endswith(';'):com=com[:-1]
                cur=dict(scope=scope,name=mm.group(1),address=mm.group(2),type=mm.group(3),comment=com.strip());syms.append(cur)
            elif cur is not None and ln.strip():
                cur['comment']=(cur['comment']+' '+ln.strip().rstrip(';')).strip()
    secs=re.findall(r'SecName:="([^"]*)";\s*ProgramData:=\s*BEGIN\s*RC:=(\d+)',t)
    mod=re.search(r'^Modified:="([^"]*)"',t,re.M)
    res[key]=dict(config=cfg,modified=mod.group(1) if mod else '',symbols=syms,sections=secs,size=len(t))
    with (out/f'symbols_{key}.csv').open('w',encoding='utf-8-sig',newline='') as fh:
        w=csv.writer(fh);w.writerow(['SourcePath','Scope','Name','Address','DataType','Comment','Confidence','VerificationStatus']);
        for s in syms:w.writerow([f.name,s['scope'],s['name'],s['address'],s['type'],s['comment'],'HIGH','VERIFIED_FROM_CXT_EXPORT'])
(out/'cxt_summary.json').write_text(json.dumps({k:dict(config=v['config'],modified=v['modified'],symbol_count=len(v['symbols']),sections=v['sections']) for k,v in res.items()},ensure_ascii=False,indent=1),encoding='utf-8')
# diff between variants
ks=sorted(res);base={s['name']:s for s in res[ks[0]]['symbols']}
for k in ks:
    cur={s['name']:s for s in res[k]['symbols']}
    print(k,len(cur),'sections',res[k]['sections'],'modified',res[k]['modified'])
    if k!=ks[0]:
        add=sorted(set(cur)-set(base));rem=sorted(set(base)-set(cur));chg=sorted(n for n in cur if n in base and (cur[n]['address']!=base[n]['address'] or cur[n]['type']!=base[n]['type']))
        print('   vs',ks[0],'added',len(add),'removed',len(rem),'addr/type changed',len(chg),chg[:8])
json.dump({k:v['symbols'] for k,v in res.items()},open(out/'_all_symbols.json','w',encoding='utf-8'),ensure_ascii=False)
