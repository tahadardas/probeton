#!/usr/bin/env python3
"""Generates artifacts/PI15004_* from the 04T model. Usage: gen_docs_04t.py <catalog.json> <model.json> <outdir>"""
import sys, json, re, collections
catf, modf, out = sys.argv[1:4]
cat = json.load(open(catf, encoding='utf-8')); mod = json.load(open(modf, encoding='utf-8'))
assert cat['source_sha256'] == mod['source_sha256']
SHA = cat['source_sha256']; tags = {t['n']: t for t in cat['tags']}; X = mod['xref']
rungs = {(r['sec'], r['n']): r for r in mod['rungs']}
def key(t): return '%s:%d:%d' % (t['ar'], t['w'], t['b'])
def acc(t, role):
    """accesses to a tag: exact bit/word key + word-level (b=-1) writes that cover a bit tag"""
    ks = [key(t)]
    if t['b'] >= 0: ks.append('%s:%d:-1' % (t['ar'], t['w']))
    seen, res = set(), []
    for k in ks:
        for sec, n, line in X.get(k, {}).get(role, []):
            if k.endswith(':-1') and t['b'] >= 0 and line.startswith('ANDW(034)'): continue  # masks handled by mask_clears
            if (sec, n, line) not in seen: seen.add((sec, n, line)); res.append((sec, n, line))
    return res
# ANDW word-mask clears: attribute to bit tags whose mask bit is 0 (e.g. ANDW 59 #FFA0 59)
mask_clears = collections.defaultdict(list)
for r in mod['rungs']:
    for line in r['ins']:
        m = re.match(r'ANDW\(034\) (\d+) #([0-9A-Fa-f]{1,4}) (\d+)$', line)
        if m and m[1] == m[3]:
            mask = int(m[2], 16)
            for b in range(16):
                if not (mask >> b) & 1: mask_clears[('CIO', int(m[1]), b)].append((r['sec'], r['n'], line))
def writers(t):
    w = acc(t, 'write')
    if t['b'] >= 0: w += [x for x in mask_clears.get((t['ar'], t['w'], t['b']), []) if x not in w]
    return w
def fmt(lst, n=6): return '; '.join('%s#%d' % (s, r) for s, r, _ in lst[:n]) + (' …+%d' % (len(lst) - n) if len(lst) > n else '')
# ------------- TAG MAP
pc = [t for t in cat['tags'] if t.get('d') == 'M2P' or 'l' in t]
rows = []
for t in pc:
    w, r = writers(t), acc(t, 'read') + acc(t, 'ref')
    cmt = t.get('d') == 'M2P'
    if w and cmt: d = 'BIDIRECTIONAL (PC-intended per comment; PLC ladder also writes/clears)'
    elif w: d = 'PLC_TO_PC (ladder writes it)'
    elif cmt: d = 'PC_TO_PLC_CANDIDATE (comment "M TO PLC"; no ladder writer)'
    elif r: d = 'PLC_INTERNAL_READ_ONLY_BY_LADDER (no writer; likely PC/HMI/input)'
    else: d = 'UNUSED_IN_LADDER'
    rows.append({'name': t['n'], 'address': t['a'], 'area': t['ar'], 'word': t['w'], 'bit': t['b'], 'type': t['t'], 'comment': t['c'],
                 'direction_by_ladder': d, 'ladder_writers': ['%s#%d' % (s, n) for s, n, _ in w], 'ladder_readers': ['%s#%d' % (s, n) for s, n, _ in r][:20],
                 'legacy_ref': t.get('l'), 'evidence': t['e'], 'write_status': 'NOT_APPROVED (see PI15004_COMMANDS.md)'})
json.dump({'source': 'docs/PI150-04T_extracted_READONLY.cxt', 'sha256': SHA, 'count': len(rows), 'tags': rows}, open(out + '/PI15004_TAG_MAP.json', 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
cnt = collections.Counter(r['direction_by_ladder'].split(' ')[0] for r in rows)
# ------------- LADDER TRACE
HS = ['MURTBAS', 'MURTBEK', 'MURTRES', 'MBEKLE', 'MBEKCOZ', 'MSURT', 'MSTART', 'MPLCBAS', 'MPLCBEK', 'MURTBIT', 'MURTSON', 'MUPDATE', 'MHAZIR', 'MMANAL', 'MGENRES']
md = ['# PI150-04T — أثر Ladder لإشارات المصافحة (Handshake)', '',
      f'المصدر: `docs/PI150-04T_extracted_READONLY.cxt` (SHA-256 `{SHA}`). استخراج Offline بـ`tools/plc_trace_04t.py`. أرقام الـrungs هي أرقام CXT المرجعي (Sections: MAIN/PANEL_MOD/PANEL_ON).',
      'مستوى الثقة: **HIGH لما يفعله الـLadder** (نص التعليمات)، **UNVERIFIED** لما يكتبه برنامج Probeton القديم فعليًا وللنسخة المحمّلة حاليًا في المتحكم.', '',
      '| الإشارة | العنوان | النوع | يكتبها الـLadder في | يقرأها/يشير إليها |', '|---|---|---|---|---|']
for n in HS:
    t = tags.get(n)
    if not t: md.append(f'| {n} | — | — | غير موجود في 04T | |'); continue
    md.append(f"| {n} | {t['a']} | {t['t']} | {fmt(writers(t)) or '—'} | {fmt(acc(t,'read')+acc(t,'ref')) or '—'} |")
md += ['', '## تفاصيل الـrungs الكاتبة', '']
for n in HS:
    t = tags.get(n)
    if not t: continue
    w = writers(t)
    if not w: continue
    md.append(f"### {n} ({t['a']})")
    for s, r, line in w[:6]:
        rr = rungs[(s, r)]; md.append(f"- `{s}#{r}` {('— ' + rr['com']) if rr['com'] else ''}: `{' ; '.join(rr['ins'])[:480]}`")
    md.append('')
md += ['## التسلسل المستنتج من الـrungs (04T)', '',
 '1. **بدء:** في وضع الحاسوب (`NOT PANEL_OK`) القيمة `MURTBAS=1` (أو `PURTBASOK`) تُفعّل `MURTBASB` (MAIN#19). في وضع اللوحة (`PANEL_OK`) يُصفّر الـPLC نفسه `MURTBAS` (MAIN#20). `MSTART` (59.01) تُضبط SET عند `MURTBASB` (MAIN#619).',
 '2. **شروط التشغيل:** `ISYSOK` AND (`IOTOMOD` OR `SEMIOTO`) AND `MURTBASB` AND NOT `MURTBEKB` تُشغّل `MONSART/AGREGA/CMSUKT/BOŞALTIM` (MAIN#26). أي أن كلمة البدء وحدها لا تكفي.',
 '3. **بدء فعلي:** `MPLCBAS` (59.02) تُضبط SET داخل منطق الإسمنت (MAIN#326).',
 '4. **انتظار:** `MURTBEK=1` (D577) → `MURTBEKB` (MAIN#592). الـPLC نفسه يضبط `MURTBEK=1` و`MPLCBEK` عند (`GENRNOT AND MURTBASB`) أو `MBEKLEB` (MAIN#621)، ويُحرّر `MBEKCOZ=1` (MAIN#622 يصفّر `MURTBEK/MBEKCOZ/MPLCBEK`).',
 '5. **نهاية الإنتاج:** `_849M` (نبضة نهاية كل التفريغات، MAIN#541) مع `MXPER > ANAPER` (MAIN#545) → SET `_494M` و**`MURTSON`** (59.00).',
 '6. **اكتمال الدفعة `MURTBIT` (59.04):** MAIN#582 يشترط `_494M AND MMIX1RES`. أي أن **MURTBIT يأتي بعد MURTSON** وليس قبله (يخالف محاكي 01T السابق)، ويعتمد على `MMIX1RES` (انظر `PI15004_MIXER_BYPASS.md`).',
 '7. **إعادة الضبط:** لا يصفّر الـPLC `MURTSON/MURTBIT` من تلقاء نفسه. طلب `MURTRES=1` (D578) → `MURTRESB` (MAIN#21) → `MGENRES=1` (MAIN#546) → `MGENRESB` يشغّل مؤقت `T0046` (0.8 ث، MAIN#46) → MAIN#47 يصفّر `MURTBAS..MKOPCOZ` والكلمة CIO 59 بقناع `#FFA0` (يصفّر 59.00–59.04 و59.06 ويُبقي 59.05 `MUPDATE` و59.07+). وفي وضع اللوحة تكتب PANEL_MOD#39 قيمة `MURTRES=1` عند نهاية الإنتاج.',
 '8. **الدفعة التالية:** `MURTRES=1` مع `MSURT=1` (D605) → `MUPDATE` (59.05) SET (MAIN#23) لمدة 5.0 ث (`T0047 #50`، MAIN#24-25).',
 '', '> المحاكي والآلة الحالية للحالات رُجّعت على هذا التسلسل في هذا الإصدار (انظر `docs/IMPLEMENTATION_AUDIT.md`).']
open(out + '/PI15004_LADDER_TRACE.md', 'w', encoding='utf-8').write('\n'.join(md) + '\n')
# ------------- COMMANDS
CMD = [('START_REQUEST', 'MURTBAS', 'level (قيمة 1) — يصفّرها الـPLC عند إعادة الضبط (MAIN#47) وفي وضع اللوحة (MAIN#20)'),
       ('HOLD_REQUEST', 'MURTBEK', 'level (قيمة 1) — يصفّرها MBEKCOZ/الـPLC (MAIN#622, #47)'),
       ('RESET_NEXT_REQUEST', 'MURTRES', 'level (قيمة 1) — يصفّرها الـPLC بعد T0046 (MAIN#47)'),
       ('HOLD_SET_REQUEST', 'MBEKLE', 'level — مقروء بـMAIN#620'),
       ('HOLD_RELEASE_REQUEST', 'MBEKCOZ', 'level — مقروء بـMAIN#593'),
       ('NEXT_BATCH_ENABLE', 'MSURT', 'level — مقروء بـMAIN#22 (يغذّي MMSURT)'),
       ('MIXER_START', 'MMIXSTR', 'خارج الخدمة — الخلاط معطّل'), ('MIXER_STOP', 'MMIXSTP', 'خارج الخدمة'), ('MIXER_RESET', 'MMIXRES', 'خارج الخدمة')]
cm = ['# PI150-04T — سجل الأوامر المرشحة (PC → PLC)', '',
      'كل أمر هنا **غير معتمد للكتابة** (`NOT_APPROVED`). الدليل المتاح: Ladder (04T) + رموز SYSBIT القديمة. الدليل غير المتاح: Capture لما يرسله Probeton فعلًا، ونسخة PLC المحملة، واختبار ميداني. التحقق بـ`NEEDS_ONSITE_VERIFICATION`.', '',
      '| CommandId | Tag | العنوان | النوع | Ladder يكتب | Ladder يقرأ | الدلالة (edge/level) | مصدر قديم | الحالة |', '|---|---|---|---|---|---|---|---|---|']
cmdjson = []
for cid, n, sem in CMD:
    t = tags.get(n)
    if not t: cm.append(f'| {cid} | {n} | — | — | — | — | {sem} | — | NO_SYMBOL_IN_04T |'); continue
    w, r = writers(t), acc(t, 'read') + acc(t, 'ref')
    st = 'OUT_OF_SERVICE' if n.startswith('MMIX') else 'NEEDS_ONSITE_VERIFICATION'
    cm.append(f"| {cid} | {n} | {t['a']} | {t['t']} | {fmt(w) or '—'} | {fmt(r) or '—'} | {sem} | {t.get('l','—')} | {st} |")
    cmdjson.append({'commandId': cid, 'tag': n, 'address': t['a'], 'ladderWriters': [f'{s}#{x}' for s, x, _ in w], 'ladderReaders': [f'{s}#{x}' for s, x, _ in r], 'semantics': sem, 'status': st, 'legacyRef': t.get('l')})
cm += ['', '**ملاحظة سلامة:** لا يوجد في Ladder 04T أي شرط يقرأ `MMIXSTR/MMIXSTP/MMIXRES` (لا مرجع سوى التصفير الجماعي في MAIN#47)، فلا أثر لها؛ تبقى `OUT_OF_SERVICE` ولا تُولَّد لها أي واجهة تشغيل.',
       'التسلسل المقترح لاختبار التحقق الميداني (قراءة أولًا): راقب `MSTART/MPLCBAS/MURTSON/MURTBIT/MUPDATE` أثناء صبّة يشغّلها الـHMI، ثم Capture للإطارات التسلسلية من Probeton القديم (سلبي)، ثم فقط بعد توقيع المشرف تُعتمد كتابة `MURTBAS` على صبّة اختبارية بلا مواد.']
json.dump(cmdjson, open(out + '/PI15004_COMMANDS.json', 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
open(out + '/PI15004_COMMANDS.md', 'w', encoding='utf-8').write('\n'.join(cm) + '\n')
# ------------- MIXER
MX = [n for n in tags if re.search(r'MIX|MX|^IMX|^_4[23]I$|^_49[03]M$|^_501M$|MIKS', n, re.I)]
mx = ['# PI150-04T — الخلاط وإشارات bypass (As-Built غير مثبت)', '',
      'المهندس السابق عطّل الخلاط **ولا يعرف أحد حتى الآن أين**. هذا الملف يوثّق ما يقوله Ladder 04T فقط. موضع التعديل الفعلي (PLC حي / أسلاك / Probeton) = `SITE_VERIFICATION_REQUIRED`.', '',
      '## ما يفعله Ladder 04T لتغذية الخلاط الراجعة (HIGH)', '',
      '- `IMX1ON` (65.13) = `OUT` من `_42I` (CIO 2.09) — «غطاء الخلاط مفتوح» (MAIN#87).',
      '- `IMX1OF` (65.14) = `OUT` من `_43I` (CIO 2.10) — «غطاء الخلاط مغلق» (MAIN#88).',
      '- `IMX2OF` (66.00) = `OUT` من `P_On` أي **دائمًا TRUE** (MAIN#239): الخلاط 2 «مغلق» افتراضيًا.',
      '- `MMIX1RES` (25.10) نبضة DIFU من: `(_490M AND _493M) OR (IMX1OF AND IMX2OF AND _501M)` (MAIN#576)، وتُضبط SET أيضًا عند إعادة ضبط الإسمنت (MAIN#44).',
      '- `MURTBIT` (59.04) تُضبط فقط عند `_494M AND MMIX1RES` (MAIN#582).', '',
      '## الأثر العملي', '',
      '1. `MURTSON` (نهاية الإنتاج) **لا تعتمد** على الخلاط (MAIN#545).',
      '2. `MURTBIT` (اكتمال الدفعة) تعتمد على `MMIX1RES`: إما مسار `_490M/_493M` الداخلي أو **حساس غطاء الخلاط المغلق الحقيقي `_43I` (CIO 2.10)** مع `_501M`.',
      '3. على مجبل بلا خلاط عامل، إن لم يكن `_43I` TRUE (مثلًا بسلك جسر/تجاوز) ولا يتحقق المسار الداخلي، قد لا تظهر `MURTBIT` وقد تتوقف دورة التفريغ التالية. **هذا ما يجب إثباته ميدانيًا قبل اعتبار أي مجبل جاهزًا.**',
      '4. 01T/02T/03T تحاكي `IMX1ON/IMX1OF` داخليًا (البِتّات 156.03/156.06 مع مؤقتات T0050/T0051) بينما 04T لا تفعل — لذا يجب معرفة أي مشروع محمّل فعلًا.', '',
      '## اختبار القراءة الميدانية المقترح (لا كتابة)', '',
      'من CX-Programmer (Online، مراقبة فقط) أو بقراءة Host Link عبر هذا البرنامج بعد اعتماد الاتصال: راقب `_42I` (2.09) و`_43I` (2.10) و`IMX1ON/IMX1OF/IMX2OF` و`MMIX1RES` و`_494M` و`MURTSON/MURTBIT` أثناء صبّة. النتيجة تحسم الفرضيات (A) محاكاة داخل PLC حي، (B) تجاوز كهربائي/ميكانيكي، (C) تعديل خارج PLC.', '',
      '## جدول الرموز ذات الصلة', '', '| الرمز | العنوان | يكتبه | يقرأه |', '|---|---|---|---|']
for n in sorted(MX, key=lambda s: (tags[s]['ar'], tags[s]['w'], tags[s]['b'])):
    t = tags[n]; w, r = writers(t), acc(t, 'read') + acc(t, 'ref')
    mx.append(f"| {n} | {t['a']} | {fmt(w, 4) or '—'} | {fmt(r, 4) or '—'} |")
open(out + '/PI15004_MIXER_BYPASS.md', 'w', encoding='utf-8').write('\n'.join(mx) + '\n')
# ------------- IO MAP (heuristic)
writtenW = {k for k, v in X.items() if v['write']}
io = ['# PI150-04T — خريطة CIO (استدلالية من الـLadder)', '',
      'جدول I/O الثنائي داخل CXT (`IOTable`) كتلة سداسية عشرية مشفرة لا تُفكّ هنا؛ **فتحه في CX-Programmer هو المرجع**. الجدول أدناه استدلال: قنوات CIO التي لا يكتبها أي Ladder هي مرشحة كمداخل فيزيائية.', '',
      '| قناة CIO | عدد الرموز | يكتبها Ladder؟ | تصنيف استدلالي | أمثلة |', '|---|---|---|---|---|']
words = collections.defaultdict(list)
for t in cat['tags']:
    if t['ar'] == 'CIO' and t['b'] >= 0: words[t['w']].append(t)
for w in sorted(words):
    ts = words[w]; wr = any(('CIO:%d:%d' % (w, t['b'])) in writtenW or ('CIO:%d:-1' % w) in writtenW for t in ts)
    cls = 'INPUT_CANDIDATE' if not wr and w < 100 else ('OUTPUT_OR_INTERNAL' if wr else 'NOT_WRITTEN')
    io.append(f"| {w} | {len(ts)} | {'نعم' if wr else 'لا'} | {cls} | {', '.join(t['n'] for t in ts[:4])} |")
open(out + '/PI15004_IO_MAP.md', 'w', encoding='utf-8').write('\n'.join(io) + '\n')
print('tagmap', len(rows), dict(cnt), 'mixer syms', len(MX), 'io words', len(words))
