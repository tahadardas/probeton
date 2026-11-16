#!/usr/bin/env python3
"""For each legacy candidate command, report the PLC symbol and how the ladder READS/WRITES it. Offline evidence only; never an approval."""
import csv,json,sys,re
leg,plc,out=sys.argv[1:4]
syms=json.load(open(plc+'/_all_symbols.json'))['PI150-01T']
by={s['name'].upper():s for s in syms if s['name']};addr={}
for s in syms:addr.setdefault(s['address'],s)
rungs=list(csv.DictReader(open(plc+'/ladder_PI150-01T.csv',encoding='utf-8-sig')))
WR1={'OUT','SET','RSET','DIFU','DIFD','OUTNOT','KEEP'}
def usage(name,address):
    rd=[];wr=[]
    for r in rungs:
        for ins in r['Mnemonics'].split(' ; '):
            p=ins.split()
            if not p:continue
            op=p[0].split('(')[0];args=p[1:]
            hit=[i for i,a in enumerate(args) if a==name or a==address]
            if not hit:continue
            ref=f"{r['Section']}#{r['Rung']}"
            if op in WR1 and hit==[0]:wr.append(ref+':'+op)
            elif op in('MOV','MOVL','BSET','XFER') and hit[0]==len(args)-1 if op!='BSET' else False:wr.append(ref+':'+op)
            else:rd.append(ref+':'+op)
    return rd,wr
cand=list(csv.DictReader(open(leg+'/05_CANDIDATE_COMMANDS.csv',encoding='utf-8-sig')))
with open(out,'w',encoding='utf-8-sig',newline='') as f:
    w=csv.writer(f);w.writerow(['Nickname','Legacy_ADR','Legacy_OM_ADR','Legacy_OM_BIT','Callback','PLC_symbol','PLC_address','PLC_type','Ladder_read_refs','Ladder_write_refs','PLC_also_writes','Evidence_status','NextAction'])
    for c in cand:
        n=c['NICKNAME'].strip().upper();s=by.get(n)
        if not s and n=='':continue
        ad=s['address'] if s else '';ty=s['type'] if s else ''
        rd,wr=usage(s['name'],ad) if s else ([],[])
        w.writerow([n,c['ADR_raw'],c['OM_ADR'],c['OM_BITNUM'],c['AXION_callback'],s['name'] if s else '',ad,ty,' '.join(rd[:12])+(' ...' if len(rd)>12 else ''),' '.join(wr[:12]),'YES' if wr else 'NO','LADDER_USAGE_FOUND_NOT_APPROVED' if s else 'NO_PLC_SYMBOL','Capture original frame + signed commissioning before any write'])
print(len(cand))
