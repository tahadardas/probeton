import sys, re, json, hashlib, os, struct
import pefile
exe = sys.argv[1]; out = sys.argv[2]
os.makedirs(out, exist_ok=True)
data = open(exe, 'rb').read()
res = {}
res['size'] = len(data)
for h in ('md5', 'sha1', 'sha256'): res[h] = getattr(hashlib, h)(data).hexdigest()
pe = pefile.PE(exe)
res['machine'] = hex(pe.FILE_HEADER.Machine); res['timestamp'] = pe.FILE_HEADER.TimeDateStamp
res['subsystem'] = pe.OPTIONAL_HEADER.Subsystem; res['entry'] = hex(pe.OPTIONAL_HEADER.AddressOfEntryPoint); res['imagebase'] = hex(pe.OPTIONAL_HEADER.ImageBase)
res['sections'] = [dict(name=s.Name.rstrip(b'\0').decode(), va=hex(s.VirtualAddress), vsize=s.Misc_VirtualSize, raw=hex(s.PointerToRawData), rsize=s.SizeOfRawData, entropy=round(s.get_entropy(), 3)) for s in pe.sections]
end = max(s.PointerToRawData + s.SizeOfRawData for s in pe.sections)
res['sections_end'] = end; res['overlay_offset'] = end; res['overlay_size'] = len(data) - end
imps = {}
for e in getattr(pe, 'DIRECTORY_ENTRY_IMPORT', []): imps[e.dll.decode()] = [i.name.decode() if i.name else f'ord{i.ordinal}' for i in e.imports]
res['imports'] = imps
rsrc = []
if hasattr(pe, 'DIRECTORY_ENTRY_RESOURCE'):
    for t in pe.DIRECTORY_ENTRY_RESOURCE.entries:
        tn = pefile.RESOURCE_TYPE.get(t.struct.Id, str(t.struct.Id)) if t.id is not None else str(t.name)
        for n in t.directory.entries:
            for l in n.directory.entries:
                rsrc.append(dict(type=tn, id=n.id, size=l.data.struct.Size, offset=hex(pe.get_offset_from_rva(l.data.struct.OffsetToData))))
res['resources'] = rsrc
ov = data[end:]
res['overlay_head_hex'] = ov[:96].hex()
res['overlay_head_ascii'] = ''.join(chr(b) if 32 <= b < 127 else '.' for b in ov[:96])

# overlay structure probes
def sig_scan(sigs):
    r = {}
    for name, s in sigs.items():
        offs = [m.start() for m in re.finditer(re.escape(s), data)]
        r[name] = dict(count=len(offs), first=[hex(o) for o in offs[:8]])
    return r
res['signatures'] = sig_scan({'MZ': b'MZ', 'PE\\0\\0': b'PE\0\0', 'VFP_runtime': b'VisualFoxProRuntime', 'FOXPRO': b'FOXPRO', 'FoxPro': b'FoxPro', 'VFP': b'Visual FoxPro', 'Microsoft.VisualFoxPro': b'Microsoft.VisualFoxPro', 'VFP8': b'vfp8', 'FXP': b'.FXP', 'fxp': b'.fxp', 'SCX': b'.scx', 'PRG': b'.PRG', 'APP': b'.APP'})

targets = ['START_PRODUCTION', 'FINISH_PRODUCTION', 'SEND_PRODUCTION_SEQ', 'BOSALTIM_ONAYI', 'GETSTACKREG', 'CALCULATE_MIXKAP1', 'MSCOMM', 'MSComm', 'MSCOMM32', 'MURTBAS', 'MPLCBAS', 'MURTSON', 'MUPDATE', 'MHAZIR', 'SYSBIT', 'SYSREG', 'PARECORD', 'PLCCOM', 'CommPort', 'PortOpen', 'Settings', 'InBufferSize', 'RThreshold', 'InputLen', 'OnComm', 'Output', 'Input', 'CheckFreq', 'SeqDelay', 'DelayBeforeStart', 'WaitInComingDataDelay', 'OMRON', 'Adres', 'Mikser', 'MIXKAP', 'SYSWAY', 'HOSTLINK', 'FCS', 'CHR(13)', 'chr(42)', '@00', 'RD', 'WD', 'KS', 'KR', 'MMIXSTR', 'MMIXSTP', 'MMIXRES', 'IMXKPAC', 'QMX1AC', 'TR_MIX']
hits = {}
for t in targets:
    b = t.encode('ascii')
    for enc, bb in (('ascii', b), ('utf16', t.encode('utf-16-le'))):
        for flags in (0, re.I):
            pass
        offs = [m.start() for m in re.finditer(re.escape(bb), data, re.I)]
        if offs: hits[f'{t}|{enc}'] = dict(count=len(offs), offsets=[hex(o) for o in offs[:30]])
res['name_hits'] = hits
json.dump(res, open(os.path.join(out, 'pe_report.json'), 'w'), indent=1, ensure_ascii=False)

# printable strings (ascii >=5) with offsets, for the whole file
strs = [(m.start(), m.group().decode('ascii')) for m in re.finditer(rb'[\x20-\x7e]{5,}', data)]
with open(os.path.join(out, 'strings_ascii.txt'), 'w', encoding='utf-8') as f:
    for o, s in strs: f.write(f'{o:08x}\t{s}\n')
res2 = dict(ascii_strings=len(strs), in_overlay=sum(1 for o, _ in strs if o >= end))
print(json.dumps({k: res[k] for k in ('size', 'sha256', 'machine', 'subsystem', 'entry', 'sections', 'sections_end', 'overlay_size', 'overlay_head_ascii', 'signatures', 'resources')}, indent=1, ensure_ascii=False)[:6000])
print('IMPORTS', {k: len(v) for k, v in imps.items()})
print('STR', res2)
print('HITS'); [print(' ', k, v['count'], v['offsets'][:6]) for k, v in hits.items()]
