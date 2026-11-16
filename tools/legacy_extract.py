#!/usr/bin/env python3
"""Read-only extractor of PLC/menu CONFIGURATION tables from legacy FoxPro DBF files.
Reads only control-map/menu tables (no customer/production rows). Never executes legacy code.
Usage: legacy_extract.py <legacy_root> --out artifacts/legacy-analysis"""
import argparse, csv, struct, hashlib, json
from pathlib import Path
ap=argparse.ArgumentParser();ap.add_argument('root');ap.add_argument('--out',default='artifacts/legacy-analysis');a=ap.parse_args()
root=Path(a.root);out=Path(a.out);out.mkdir(parents=True,exist_ok=True)
def read_dbf(p):
    d=p.read_bytes();n,hl,rl=struct.unpack_from('<IHH',d,4);fl=[];i=32
    while i+32<=hl and d[i]!=0x0d:
        s=d[i:i+32];fl.append((s[:11].split(b'\0')[0].decode('ascii','replace'),chr(s[11]),s[16],s[17]));i+=32
    rows=[]
    for r in range(n):
        o=hl+r*rl;rec=d[o:o+rl]
        if len(rec)<rl:break
        deleted=rec[0:1]==b'*';pos=1;row={}
        for nm,t,w,dc in fl:
            raw=rec[pos:pos+w];pos+=w;s=raw.decode('cp1254','replace').strip()
            if t=='L':v={'T':True,'Y':True,'F':False,'N':False}.get(s.upper(),None)
            elif t=='N':
                try:v=int(s) if s and dc==0 else (float(s) if s else None)
                except ValueError:v=None
            else:v=s
            row[nm]=v
        rows.append((r+1,deleted,row))
    return fl,rows
T=['SYSBIT','SYSREG','PARECORD','INOUT','PDT','PLCCOM']
data={}
for t in T:
    for base in ('FILES','FILES1'):
        p=root/base/f'{t}.DBF'
        if p.exists():data[(base,t)]=read_dbf(p)
def bval(v):return '' if v is None else v
HDR=['SourcePath','RecordNumber','RawField','InterpretedValue','Confidence','VerificationStatus','NextAction']
# 04 tags
cols=['Kind','Source','Rec','Deleted','Nickname','ADR','Bit','TM_ADR','TM_Bit','OM_ADR','OM_Bit','Description','WRITE','AKTIF','Axion_Callback','TUR','Flags']+HDR[2:]
with (out/'04_PLC_TAGS.csv').open('w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['Kind','SourcePath','RecordNumber','Deleted','NICKNAME','ADR_raw','BITNUM','TM_ADR','TM_BITNUM','OM_ADR','OM_BITNUM','ACIKLAMA','WRITE','AKTIF','AXION','TUR','TrueFlags','RawField','InterpretedValue','Confidence','VerificationStatus','NextAction'])
    for t in ('SYSBIT','SYSREG','PARECORD','INOUT'):
        fl,rows=data[('FILES',t)]
        for rn,dl,r in rows:
            flags=';'.join(k for k,v in r.items() if v is True and k not in('WRITE','AKTIF'))
            adr=r.get('ADR','')
            w.writerow([t,f'FILES/{t}.DBF',rn,dl,r.get('NICKNAME',''),adr,bval(r.get('BITNUM')),bval(r.get('TM_ADR')),bval(r.get('TM_BITNUM')),bval(r.get('OM_ADR',r.get('OM_RNO'))),bval(r.get('OM_BITNUM')),r.get('ACIKLAMA',''),bval(r.get('WRITE')),bval(r.get('AKTIF')),r.get('AXION',''),bval(r.get('TUR')),flags,'ADR',adr,'LOW','UNVERIFIED','Map via CX-Programmer cross-reference + golden capture'])
# 05 candidate commands
with (out/'05_CANDIDATE_COMMANDS.csv').open('w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['SourcePath','RecordNumber','NICKNAME','ADR_raw','BITNUM','OM_ADR','OM_BITNUM','ACIKLAMA','WRITE','AXION_callback','AKTIF','RawField','InterpretedValue','Confidence','VerificationStatus','NextAction'])
    cnt=0
    for rn,dl,r in data[('FILES','SYSBIT')][1]:
        if r.get('WRITE') is True or (r.get('AXION') or ''):
            cnt+=1;w.writerow(['FILES/SYSBIT.DBF',rn,r['NICKNAME'],r['ADR'],r['BITNUM'],r['OM_ADR'],r['OM_BITNUM'],r['ACIKLAMA'],r['WRITE'],r['AXION'],r['AKTIF'],'WRITE/AXION','candidate command','LOW','UNVERIFIED_DO_NOT_WRITE','Needs Ladder cross-reference, handshake and signed allowlist entry'])
# 02 UI
with (out/'02_UI_FUNCTIONS.csv').open('w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['SourcePath','RecordNumber','PARENT_ID','NODE_ID','TITLE','CMD','KOD','RIGHT','RawField','InterpretedValue','Confidence','VerificationStatus','NextAction'])
    for rn,dl,r in data[('FILES','PDT')][1]:
        w.writerow(['FILES/PDT.DBF',rn,r['PARENT_ID'],r['NODE_ID'],r['TITLE'],r['CMD'],r['KOD'],r['RIGHT'],'CMD',r['CMD'],'MEDIUM','UNVERIFIED','Locate screen source (SCX/PRG missing) or capture UI behavior'])
# stats
st={}
for (b,t),(fl,rows) in data.items():
    st[f'{b}/{t}']=dict(records=len(rows),deleted=sum(1 for x in rows if x[1]))
sb=data[('FILES','SYSBIT')][1]
st['SYSBIT_summary']=dict(write_T=sum(1 for x in sb if x[2]['WRITE'] is True),axion_nonempty=sorted({x[2]['AXION'] for x in sb if x[2]['AXION']}),aktif_T=sum(1 for x in sb if x[2]['AKTIF'] is True),tur_values=sorted({x[2]['TUR'] for x in sb if x[2]['TUR'] is not None}),distinct_adr=len({x[2]['ADR'] for x in sb}))
sr=data[('FILES','SYSREG')][1]
st['SYSREG_summary']=dict(aktif_T=sum(1 for x in sr if x[2]['AKTIF'] is True),tur_values=sorted({x[2]['TUR'] for x in sr if x[2]['TUR'] is not None}),distinct_adr=len({x[2]['ADR'] for x in sr}))
st['PLCCOM']={b:[x[2] for x in data[(b,'PLCCOM')][1]] for b in ('FILES','FILES1')}
(out/'04_extract_stats.json').write_text(json.dumps(st,ensure_ascii=False,indent=1),encoding='utf-8')
# 11 diffs: all files FILES vs FILES1 by hash; row-diff only on config tables
def h(p):return hashlib.sha256(p.read_bytes()).hexdigest()
A={p.name.upper():p for p in (root/'FILES').iterdir() if p.is_file()};B={p.name.upper():p for p in (root/'FILES1').iterdir() if p.is_file()}
same=[];diff=[];onlyA=sorted(set(A)-set(B));onlyB=sorted(set(B)-set(A))
for k in sorted(set(A)&set(B)):
    (same if h(A[k])==h(B[k]) else diff).append(k)
L=['# 11 — FILES vs FILES1 (hash-level; row-level only for configuration tables)\n',f'- identical: {len(same)}\n',f'- different: {len(diff)}\n',f'- only in FILES: {len(onlyA)}\n',f'- only in FILES1: {len(onlyB)}\n','\n## Different files\n']
for k in diff:L.append(f'- {k}: {A[k].stat().st_size} vs {B[k].stat().st_size} bytes\n')
L.append('\n## Only in FILES\n');L+= [f'- {k}\n' for k in onlyA];L.append('\n## Only in FILES1\n');L+=[f'- {k}\n' for k in onlyB]
L.append('\n## Config tables row-level differences\n')
for t in T:
    ra=data[('FILES',t)][1];rb=data[('FILES1',t)][1]
    dif=[(x[0],x[2],y[2]) for x,y in zip(ra,rb) if x[2]!=y[2]]
    L.append(f'- {t}: {len(ra)} vs {len(rb)} rows, {len(dif)} differing rows\n')
    for rn,x,y in dif[:20]:
        ch={k:(x[k],y[k]) for k in x if x[k]!=y[k]};L.append(f'    - rec {rn}: {ch}\n')
(out/'11_LEGACY_DATA_DIFFS.md').write_text(''.join(L),encoding='utf-8')
print(json.dumps(st['SYSBIT_summary'],ensure_ascii=False));print(json.dumps(st['SYSREG_summary'],ensure_ascii=False));print('PLCCOM',st['PLCCOM']);print('candidates',cnt);print('same',len(same),'diff',len(diff),'onlyA',len(onlyA),'onlyB',len(onlyB))
