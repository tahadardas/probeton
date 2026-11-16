# تسليم أدوات GitHub إلى Claude Code — مشروع Probeton

هذه الحزمة تُعِدّ **التحليل الكامل Offline** للبرنامج القديم، لا تشغيل المجبل.

## بنية المجلد المطلوبة

```text
D:\\PlantControl\\
  propeton\\                  # المجلد القديم، لا تعدّل محتواه
  Probeton_ClaudeCode_Kit\\
    CLAUDE.md
    MASTER_CLAUDE_CODE_PROMPT_AR.md
    GITHUB_REPOSITORIES.csv
    ANALYSIS_CHECKLIST.csv
    reference\\
  analysis-tools\\            # الأدوات الخارجية في منطقة معزولة
  analysis-output\\           # تقارير التحليل ومخرجاته فقط
```

إذا كانت الملفات داخل Probeton.zip فاستخرجها إلى مجلد مصدر جديد غير مُشغل ويفضل نسخة للقراءة فقط. اسم الجذر الداخلي قد يكون `Probeton`؛ لا تخلط بين اسم zip واسم المجلد الذي حددته.

## التهيئة

1. افتح Claude Code من `D:\\PlantControl\\Probeton_ClaudeCode_Kit` أو اجعل هذا المجلد مساحة العمل. وفر له صلاحية **قراءة نسخة مصدر المشروع فقط**، والكتابة في `analysis-output` فقط.
2. أعطه النص: `اقرأ CLAUDE.md ثم MASTER_CLAUDE_CODE_PROMPT_AR.md ونفّذ التحليل Offline على نسخة propeton؛ لا تفتح COM أو PLC أو EXE في بيئة إنتاج. ابدأ بتقرير الجاهزية والجرد.`
3. يراجع Claude Code تراخيص الأدوات ومتطلبات إصدارها ويثبتها/يشغلها في بيئة Windows افتراضية منفصلة بعد مراجعة المستخدم (أوامر التنصيب لا تُنفذ على PC الإنتاج).
4. اجلب إصدارات Windows الرسمية من Releases الخاصة بالمشاريع؛ لا تبنِ Ghidra من GitHub إلا عند الحاجة.
5. REA ليس Decompiler مستقلًا؛ يجب ربطه بمحرك Ghidra/Hopper/IDA. ومحلل CXP لا يثبت دعم CPU12 وحده.
6. أداة FoxLift تدعم VFP9 حسب README؛ لا ضمان لفك VFP8. اطلب طباعة حالة `inspect` والرفض إن لم يدعم.
7. لا تتعامل مع اختلاف بصمات EXE القديمة والجديدة كإثبات تعطيل خلاط دون مقارنة محتواهما.

## أوامر أولية قليلة وآمنة — على نسخة ملفية Offline

```powershell
Get-ChildItem 'D:\PlantControl\propeton' -Recurse -File |
  Get-FileHash -Algorithm SHA256 |
  Export-Csv 'D:\PlantControl\analysis-output\source-hashes.csv' -NoTypeInformation
```

`foxlift inspect` بعد تثبيت FoxLift على بيئة اختبار ملائمة (لا تنفذه داخل جهاز الإنتاج):

```powershell
foxlift inspect 'D:\PlantControl\propeton\probeton.exe' --json
```

إن لم يوجد EXE في الجذر، يجب تحديده من الجرد بدل فرض المسار. اقرأ خيارات CLI من إصدار الأداة المثبت قبل اعتماد الأمثلة.

## المستودعات التي نحتاجها بالفعل
- الأدوات الأساسية: REA, FoxLift, Ghidra, GhidraMCP, Cx-Proggrammer-MCP, dbfread.
- أدوات التدقيق: Detect-It-Easy, pefile, FLOSS, capa, ethanfurman/dbf.
- أدوات تحليل تسجيلات الاتصال Offline فقط: pyserial (loopback/files). `Serial-port-monitor` غير مفضل على المجبل لأنه يتطلب اعتراض أو إعادة توجيه COM فعليًا.
- غير مناسب: RsaCtfTool (تشفير RSA وليس CXP), ILSpy (EXE الحالي ليس .NET مُدارًا).

## معلومات المصدر السابق
فحص أرشيف سابق أكد وجود `Probeton/probeton.exe` و`Probeton/PROBETON.INI` و`FILES/SYSBIT.DBF` و`SYSREG.DBF` و`PARECORD.DBF` و`PI150-01T.cxp`...`PI150-04T.cxp` وأرشيف HMI. هذه نتائج **تاريخية**، لا تضمن النسخة المحملة على PLC اليوم. راجع تقارير `reference/`.

## الحدود التي لا تنازل عنها
- ممنوع كتابة أي بيانات للـPLC أو تغيير الـLadder أو تعطيل الحمايات.
- ممنوع فتح الاتصال التسلسلي الفعلي أثناء الإنتاج.
- الخلاط خارج الخدمة ولا يمكن إعادة تمكينه بتغيير إعداد افتراضي.
- الاختبار يبدأ بمحاكاة/سجلات Offline، ثم فحوص ميدانية فقط عبر إجراءات مستقلة بإشراف مهندس صناعي.
