#!/usr/bin/env python3
"""Cross-check legacy SYSBIT/SYSREG tags against CX-Programmer symbols (from cxt_extract.py). Offline, read-only."""
import csv,json,sys
leg,cxt,out=sys.argv[1:4]
allsym=json.load(open(cxt+'/_all_symbols.json'))
by={k:{s['name'].upper():s for s in v if s['name']} for k,v in allsym.items()}
addr={}
for sy in allsym['PI150-01T']:addr.setdefault(sy['address'],sy)
rows=[r for r in csv.DictReader(open(leg+'/04_PLC_TAGS.csv',encoding='utf-8-sig')) if r['Kind'] in('SYSBIT','SYSREG')]
stat={}
with open(out,'w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['Kind','SourcePath','RecordNumber','Nickname','ADR_raw','OM_ADR','OM_BITNUM','PLC_symbol_address','PLC_data_type','PLC_comment','Hypothesis_address','PLC_symbol_at_hypothesis_address','Hypothesis_matches','Confidence','VerificationStatus','NextAction'])
    for r in rows:
        n=r['NICKNAME'].strip().upper();k=r['Kind']
        s=by['PI150-01T'].get(n) if n else None
        try:ow=int(float(r['OM_ADR']));ob=int(float(r['OM_BITNUM'] or 0))
        except:ow=None;ob=0
        hasbit=bool((r['OM_BITNUM'] or '').strip());hyp=((f'{ow}.{16-ob:02d}' if hasbit else f'D{ow}') if k=='SYSBIT' else f'D{ow}') if ow is not None else ''
        if n and not s and hyp in addr:st='address_only'
        elif not n and hyp in addr:st='unnamed_addr_found'
        elif not n:st='unnamed'
        elif not s and not n:st='unnamed'
        elif not s:st='not_in_cxt'
        else:st='match' if s['address']==hyp else 'mismatch'
        stat[(k,st)]=stat.get((k,st),0)+1
        conf='HIGH' if s else 'LOW';ver='VERIFIED_NAME_AND_ADDRESS_IN_CXT' if (s and st=='match') else ('NAME_FOUND_ADDRESS_DIFFERS' if s else 'UNVERIFIED')
        w.writerow([k,r['SourcePath'],r['RecordNumber'],n,r['ADR_raw'],r['OM_ADR'],r['OM_BITNUM'],s['address'] if s else '',s['type'] if s else '',s['comment'] if s else '',hyp,(addr[hyp]['name'] if hyp in addr else ''),st,conf,ver,'' if st=='match' else 'Resolve manually in CX-Programmer cross reference'])
for k,v in sorted(stat.items()):print(k,v)
