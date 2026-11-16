#!/usr/bin/env python3
"""Parse ladder rungs (mnemonic source lists) from CX-Programmer .cxt exports and build a symbol cross-reference. Offline/read-only."""
import re,sys,csv,json
from pathlib import Path
src=Path(sys.argv[1]);out=Path(sys.argv[2]);out.mkdir(parents=True,exist_ok=True)
syms=json.load(open(out/'_all_symbols.json'))
READ={'LD','LD NOT','AND','AND NOT','OR','OR NOT','TIM','CMP','CMPL'}
for f in sorted(src.glob('*.cxt')):
    key=f.name.split('.')[0]
    t=f.read_bytes().decode('cp1254',errors='replace')
    addr2name={s['address']:s['name'] for s in syms[key] if s['name']}
    names={s['name'] for s in syms[key] if s['name']}
    rungs=[];xref=[]
    for sm in re.finditer(r'SecName:="([^"]*)";\s*ProgramData:=(.*?)(?=\n\s*IEC1131Type:=|\Z)',t,re.S):
        sec=sm.group(1);body=sm.group(2)
        parts_=re.split(r'\n\s*R\[(\d+)\]:=\s*\r?\n',body)
        for i in range(1,len(parts_),2):
            n=int(parts_[i]);ch=parts_[i+1]
            cm=re.search(r'Com:=(.*?)Flags:=',ch,re.S);com=cm.group(1) if cm else ''
            com=re.sub(r'\$\?St\$Bk\?_#\[\d+\]','',com).strip().strip(';').strip('"').strip()
            sm2=re.search(r'SL:=\s*\$\?St\$Bk\?_#\[\d+\]\r?\n(.*?)\$\?St\$Bk\?_#\[\d+\]',ch,re.S)
            lines=[l.rstrip() for l in (sm2.group(1).splitlines() if sm2 else []) if l.strip() and not l.startswith("'")]
            rungs.append((sec,n,com.replace('\r',' ').replace('\n',' | ')[:200],' ; '.join(lines)))
            for l in lines:
                parts=l.split()
                op=parts[0] if parts else ''
                for a in parts[1:]:
                    nm=a if a in names else addr2name.get(a)
                    if nm:xref.append((nm,sec,n,op,l))
    with (out/f'ladder_{key}.csv').open('w',encoding='utf-8-sig',newline='') as fh:
        w=csv.writer(fh);w.writerow(['SourcePath','Section','Rung','Comment','Mnemonics','Confidence','VerificationStatus']);
        for sec,n,c,m in rungs:w.writerow([f.name,sec,n,c,m,'HIGH','VERIFIED_FROM_CXT_EXPORT'])
    with (out/f'xref_{key}.csv').open('w',encoding='utf-8-sig',newline='') as fh:
        w=csv.writer(fh);w.writerow(['Symbol','Section','Rung','Opcode','Instruction']);w.writerows(xref)
    print(key,'rungs',len(rungs),'xrefs',len(xref))
