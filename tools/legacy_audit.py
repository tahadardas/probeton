#!/usr/bin/env python3
"""Read-only inventory & DBF header auditor. Does not execute legacy binaries or export personal record data."""
import argparse, csv, datetime, hashlib, json, os, struct, zipfile
from pathlib import Path

p=argparse.ArgumentParser();p.add_argument('path',help='folder propeton or legacy ZIP');p.add_argument('--out',default='artifacts/legacy-analysis');a=p.parse_args()
source=Path(a.path);out=Path(a.out);out.mkdir(parents=True,exist_ok=True)
if not source.exists():raise SystemExit(f'Missing legacy source: {source}')
rows=[]; dbfs=[]
def dbf_header(data,path):
 if len(data)<32 or data[0] not in (2,3,4,0x30,0x31,0x32,0x43,0x63,0x83,0x8B,0xF5): return
 record_count=struct.unpack_from('<I',data,4)[0]
 headlen, reclen=struct.unpack_from('<HH',data,8)
 if headlen>len(data) or headlen<33 or reclen<1:return
 fields=[];i=32
 while i+32<=headlen and data[i]!=0x0d:
  slot=data[i:i+32];name=slot[:11].split(b'\0',1)[0].decode('ascii','replace')
  if name:fields.append({'field':name,'type':chr(slot[11]),'width':slot[16],'decimal':slot[17]})
  i+=32
 dbfs.append({'path':path,'records':record_count,'header_bytes':headlen,'record_bytes':reclen,'fields':fields,'codepage_marker':data[29]})

def record(name,data):
 h=hashlib.sha256(data).hexdigest();ext=Path(name).suffix.lower()
 rows.append((name,len(data),ext,h))
 if ext=='.dbf':dbf_header(data,name)

if source.is_file() and source.suffix.lower()=='.zip':
 with zipfile.ZipFile(source) as z:
  for f in z.infolist():
   if f.is_dir():continue
   if f.file_size>200_000_000:continue
   record(f.filename,z.read(f))
else:
 for f in source.rglob('*'):
  if f.is_file():
   name=str(f.relative_to(source))
   try:record(name,f.read_bytes())
   except (OSError,PermissionError) as e: print('SKIP',name,str(e))
with (out/'00_SOURCE_INVENTORY.csv').open('w',encoding='utf-8-sig',newline='') as f:
 w=csv.writer(f);w.writerow(['source_path','bytes','extension','sha256']);w.writerows(sorted(rows))
(out/'03_DB_SCHEMA.json').write_text(json.dumps(dbfs,ensure_ascii=False,indent=2),encoding='utf-8')
with (out/'03_DB_SCHEMA.csv').open('w',encoding='utf-8-sig',newline='') as f:
 w=csv.writer(f);w.writerow(['source_path','records','field','type','width','decimal','codepage_marker'])
 for d in dbfs:
  for x in d['fields']:w.writerow([d['path'],d['records'],x['field'],x['type'],x['width'],x['decimal'],d['codepage_marker']])
summary={'source':str(source),'file_count':len(rows),'dbf_files':len(dbfs),'extension_count':{e:sum(1 for r in rows if r[2]==e) for e in sorted({r[2] for r in rows})},'warning':'NO EXECUTION / NO PLC CONNECTION / NO DATA ROW EXPORT'}
(out/'00_SUMMARY.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(summary,ensure_ascii=False,indent=2))
