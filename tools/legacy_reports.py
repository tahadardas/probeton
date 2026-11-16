#!/usr/bin/env python3
"""Read-only inventory of FoxPro report layouts (.FRX = DBF). Extracts report title/expressions, not data."""
import csv,struct,sys
from pathlib import Path
root=Path(sys.argv[1]);out=Path(sys.argv[2])
def memo(frt,blk,bs):
    if not frt or blk<=0:return b''
    o=blk*bs
    if o+8>len(frt):return b''
    ln=struct.unpack_from('>I',frt,o+4)[0]
    return frt[o+8:o+8+ln]
def read(p):
    d=p.read_bytes();n,hl,rl=struct.unpack_from('<IHH',d,4);fl=[];i=32
    fp=None
    for ext in ('.frt','.FRT','.Frt'):
        q=p.with_suffix(ext)
        if q.exists():fp=q.read_bytes();break
    bs=struct.unpack_from('>H',fp,6)[0] if fp and len(fp)>8 else 64
    while i+32<=hl and d[i]!=0x0d:
        s=d[i:i+32];fl.append((s[:11].split(b'\0')[0].decode('ascii','replace'),chr(s[11]),s[16]));i+=32
    for r in range(n):
        rec=d[hl+r*rl:hl+(r+1)*rl];pos=1;row={}
        for nm,t,w in fl:
            raw=rec[pos:pos+w];pos+=w
            row[nm]=memo(fp,struct.unpack('<I',raw)[0],bs) if (t=='M' and w==4) else raw
        yield r+1,rec[0:1]==b'*',row
rows=[];summ=[]
for lang in ('REPORTS','REPORTS_ar','REPORTS_eng','REPORTS_rus','REPORTS_tr'):
    for p in sorted((root/lang).rglob('*')):
        if p.suffix.lower()!='.frx':continue
        n=0;exprs=0
        try:
            for rn,dl,r in read(p):
                n+=1
                ot=r.get('OBJTYPE',b'').strip()
                ex=r.get('EXPR',b'')
                ex=ex.decode('cp1256' if lang=='REPORTS_ar' else ('cp1251' if lang=='REPORTS_rus' else 'cp1254'),'replace').replace('\0','').strip() if isinstance(ex,bytes) else ''
                if ex and ot in (b'5',b'8',b'1',b'     5',b'    5') or (ex and ot.strip() in (b'5',b'8',b'1')):
                    exprs+=1
                    rows.append([str(p.relative_to(root)).replace('\\','/'),rn,'EXPR',ex[:200],'MEDIUM','UNVERIFIED','Map to DB source / WPF report field'])
        except Exception as e:summ.append([str(p),'ERR',str(e)]);continue
        summ.append([str(p.relative_to(root)).replace('\\','/'),n,exprs])
with (out/'09_REPORTS.csv').open('w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['SourcePath','RecordNumber','RawField','InterpretedValue','Confidence','VerificationStatus','NextAction']);w.writerows(rows)
with (out/'09_REPORTS_summary.csv').open('w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['report','layout_records','expressions']);w.writerows(summ)
print(len(summ),'reports',len(rows),'expressions')
