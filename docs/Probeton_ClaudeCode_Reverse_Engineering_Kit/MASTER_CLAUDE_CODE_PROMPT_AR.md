# برومبت Claude Code الرئيسي — Forensic Reverse Engineering of Probeton

## الدور والهدف
اعمل بصفة فريق متعدد التخصصات: Visual FoxPro 8 reverse engineer، ومهندس Windows PE/COM، ومهندس OMRON CJ1M PLC، ومهندس عمليات إنتاج خرسانة، ومهندس C# WPF، ومراجع سلامة أنظمة التحكم. أريد فهم **الكيفية الدقيقة** لعمل برنامج Probeton القديم حتى نتمكن من بناء بديل متوافق تحت Windows باستخدام C#/.NET 10/WPF/SQLite **دون تغيير Ladder الموجود بالمتحكم** ودون تعطيل الإنتاج.

نقطة السلامة الحاسمة: **الخلاط الميكانيكي خارج الخدمة حاليًا، وسبق أن أجرى مهندس تعديلًا/إلغاء له**. لا نعرف هل التغيير موجود في PLC أم EXE أم قواعد DBF أم HMI أم مجموعة منها. لا تفترض أن ملفات 2010–2012 تمثل النظام الحي، ولا تعِد تفعيل الخلاط، ولا تغيّر أو تتجاوز أي شرط حماية.

هذه مهمة **تحليل ثابت Offline فقط**. لا تبنِ برنامج تحكم فعليًا ولا ترسل أوامر ولا تربط أي جهاز إنتاج في هذه المرحلة. عند الحاجة إلى تجربة عملية، أنشئ محاكيًا منفصلًا وتغذية بيانات تجريبية مسجلة بلا وصول للشبكة/المنافذ.

## المسارات
- مجلد المصدر الأصلي يقدمه المستخدم باسم `propeton`؛ قد يحتوي أرشيف ZIP بداخله جذرًا باسم `Probeton`. اكتشف الاسم الفعلي دون تخمين.
- التقرير السابق — إن وجد — في `reference/`. تحقق منه بالملفات الأصلية.
- العمل دائمًا على **نسخة قراءة فقط** من الملفات الأصلية مع SHA-256؛ كتابة المخرجات حصرًا داخل `analysis-output/` وأدوات طرف ثالث داخل `analysis-tools/` المنفصل. لا تعدّل محتويات `propeton`.
- لا ترفع EXE أو CXP/DBF أو ملف موظفين/زبائن إلى SaaS إلا بموافقة صريحة.

## المراجع البرمجية
اقرأ `GITHUB_REPOSITORIES.csv` و`README_AR.md`. ركّز على:
1. https://github.com/morluto/rea — REA orchestration (لا يغني عن محرك decompiler).
2. https://github.com/foxlift/foxlift — أداة VFP9 فقط بحسب التوثيق؛ جرّب `foxlift inspect` على نسخ VFP8 ودوّن التوافق، ثم `decompile/extract` فقط إذا ثبت أن ذلك مدعوم. نتائج partial ليست نسخة موثوقة.
3. https://github.com/NationalSecurityAgency/ghidra و https://github.com/LaurieWired/GhidraMCP — Native PE + imports + COM boundaries + strings/cross refs.
4. https://github.com/BlackUppsss/Cx-Proggrammer-MCP — CXP/CXT Parser ومراجع Ladder بالقراءة فقط؛ دعم CJ1M-CPU12 غير مثبت اختباريًا.
5. https://github.com/olemb/dbfread — DBF/FPT وفك الترميز والتعاريف.
6. https://github.com/horsicq/Detect-It-Easy و https://github.com/erocarrera/pefile و https://github.com/mandiant/flare-floss — file triage وتحليل النصوص والموارد.
7. https://github.com/mandiant/capa — مؤشرات قدرات PE كأداة مساعدة وليست مصدرًا لحقيقة FoxPro business logic.
8. https://github.com/pyserial/pyserial — لا تفتح أي COM حقيقي. فقط تحليل بيانات Serial مسجلة مسبقًا أو محاكاة loopback معزولة.

قبل تثبيت أي أداة: اقرأ README/SECURITY/LICENSE، ثبّت إصدارًا موثقًا أو commit SHA، افحص تبعياتها، واستخدم VM معزولة قدر الإمكان. إن لم تكن الأداة متاحة، سجّل BLOCKED بدل ادعاء تنفيذها. **لا تنسخ مكونات طرف ثالث إلى منتجنا دون تقييم التراخيص** (FoxLift مرخص AGPL بحسب الموقع).

## المرحلة 0 — Evidence Preservation
- أنشئ snapshot لجرد شجري تام: الحجم، modified UTC، SHA-256، النوع، امتداد الملف، مجموع المكررات الثنائية، ملف منشأ لكل عنصر.
- قارن نسخ `FILES/` و`FILES1/` وملفات CXP/BAK وأي EXE بدائل.
- احمِ الملفات الأصلية، واحتفظ بسجل الأداة والإصدار والأمر والمخرجات ووقت التشغيل. عند مراجعة تقرير سابق، افصل الأدلة التاريخية عن الحقائق الحالية.
- لا تشغّل EXE في بيئة حية؛ أي فحص ديناميكي يحتاج VM منفصلة لا تتصل بPLC ولا بحسابات الإنتاج وموافقات صريحة.

## المرحلة 1 — برنامج Windows التنفيذي وVisual FoxPro
ابدأ بـ`probeton.exe` وكافة DLL/OCX/FLL/COM والملفات التنفيذية المرافقة:
- PE architecture, entry point, sections, imports/exports, resources, manifest, overlay, signatures, codepage, packers، المعرفات النصية.
- تأكد من بصمة Visual FoxPro Runtime 8 بأدلة import/manifest/bytecode. **لا تستخدم Ghidra وحده لاستنتاج منطق FoxPro المترجم**.
- جرّب FoxLift في `inspect` على نسخة EXE؛ إن لم يدعم VFP8، سجّل رسالة الرفض وبدائل تحليل metadata وstrings والمراجع؛ لا تلفق PRG.
- إذا نجح استخراج مصدر جزئي، استخرج كل الإجراءات والدوال والنماذج والأحداث المتاحة، وحدد الأسطر المسترجعة والمفقودة، cross-reference بين أسماء الإجراءات والجداول وSerial API.
- حدد استعمال MSCOMM32.OCX، حدث OnComm، Open/Close Port، Input/Output، DCB configurations، clocks/timeouts، retry logic، buffering، error handling، ومواضع إرسال الأوامر وإجابة PLC. لا تؤكد أي frame لم تجده في bytes أو traces محفوظة.
- صمّم `CallGraph.csv` و`EXE_Strings_Evidence.csv` و`Recovered_Procedures.csv` و`EXE_Unknowns.md`.

## المرحلة 2 — DBF/FPT/CDX + منطق العمل
- افحص جميع DBF بواصفات الحقول والنوع والطول والدقة والترميز والمفاتيح والـrelationships المحتملة والسجلات المكررة والملغاة، مع فحص FPT المتصلة.
- ملفات الأولوية: `SYSBIT.DBF`, `SYSREG.DBF`, `PARECORD.DBF`, `INOUT.DBF`, `PDT.DBF`, ملفات الوصفات والمواد والعملاء والطلبيات والصبات والنتائج وحركات المخزون.
- عرّف المعنى التشغيلي لكل حقل — **المؤكد من المصدر** مقابل المستنتج.
- استخرج مراحل دورة الصبة: تحميل أمر، وزن المواد، الفروقات، تثبيت القيم، فتح/إغلاق البوابات، تدفق المياه، المواد المضافة، تفريغ المواد، تأكيد انتهاء الدفعة، إيقاف/استئناف. لا تفترض وجود/عمل خلاط حالي.
- ادرس ترميز قيم الأوزان والعدادات/BCD/Integers/Scaling من إشارات المصادر؛ أي فرضية وحدة أو معادلة تحتاج مصدرًا/مثالًا صالحًا.
- طبّق اختبارات round-trip على النسخ، ولا تنفذ أي كتابة على DBF الأصلية؛ نقل البيانات إلى SQLite لاحقًا بعد قبول المخطط.
- مخرجات: `DB_SCHEMA.csv`, `BUSINESS_RULES.md`, `PLC_TAGS_DB_MAP.csv`, `RECIPES_FLOW.md`, `MIGRATION_MAP.md`.

## المرحلة 3 — CXP/CXT/Ladder CJ1M-CPU12
- حلّل مشاريع `PI150-01T`, `PI150-02T`, `PI150-03T`, `PI150-04T` وملفات BAK دون تغييرها. ثبّت نجاح فك CXP بمخرجات CXT وتحقق من سلامة البنية واسم CPU.
- قارن دلاليًا Instructions, Rungs, Routines, Cross References, timers/counters, MOV/Math, branch logic, read/write/coils, set/reset, I/O tables, symbol mappings.
- تحقق خصوصًا من `91.00` مقابل `191.00`, `96.00` مقابل `196.00`, `156.00..156.06`, `T0050/T0051`, `MIXERON`, `MIXEROFF`, `MIXER`, والرموز `MMIXSTR`, `MMIXSTP`, `MMIXRES`, `MURTBAS`.
- لاحظ أن 03T و04T تختلفان في MAIN وفي 8 bytes من كتلة I/O Table تاريخيًا؛ لا تفسر هذه bytes دون مقارنة CX-Programmer.
- Settings في مشروع CX-Programmer وإعدادات COM المستخدمة لاتصال البرمجة ليست بالضرورة هي إعدادات Serial الخاصة بEXE.
- ممنوع استعمال وظائف MCP: replace/insert/delete/patch/save/write/create_project؛ استخدم project_diff, get_rungs, cross_reference_address, program_diagnostics_tool ونظائرها للقراءة فقط.
- مخرجات: `CXP_COMPARISON.xlsx` أو CSV، `REGISTER_MAP.csv`, `INSTRUCTION_XREF.csv`, `IO_DIFF.md`, `LADDER_EVIDENCE.md`, `UNKNOWN_CURRENT_PLC.md`.
- لا تختَر نسخة 'النهائية' بناءً على التاريخ. لا يتأكد برنامج PLC الحي إلا بتصدير/مقارنة رسمية بواسطة مهندس الموقع وفق إجراء منفصل.

## المرحلة 4 — واجهات Windows القديمة وOMRON HMI
- افصل Windows Probeton EXE (Visual FoxPro forms والمكونات) عن مشروع شاشة OMRON NS `PI150B.IPP` وملفات `IPW`.
- من Windows EXE/DBF/report files استخرج قائمة كل نافذة وحقل وزر، keyboard shortcuts، navigation، forms، menus، validation، print flows، والتوابع التي تتصل بالـPLC.
- من HMI IPP/IPW استخرج أسماء الشاشات والأزرار وعناوينها وmacros/configuration إن كانت قابلة للوصول؛ قد يتطلب CX-Designer export offline؛ لا تدّع استخراج خصائص ثنائية لم تُفك.
- أنشئ `UI_SCREEN_CATALOG.csv`: شاشة|المصدر|الزر|الفعل|الإشارة|اتجاه العملية|شرط السماح|الدليل|بديل WPF.
- اقترح UX عصريًا دون نقل أخطاء التنقل القديم أو تجاوز interlocks: Dashboard إنتاج، الموازين، الوصفات، المواد، السجلات، إنذارات، تقارير، الصيانة، إدارة المستخدمين.

## المرحلة 5 — بروتوكول الاتصال
- اجمع الأدلة من EXE وINI ومن Ladder وHMI، وافصلها عن توقعاتنا. البيانات التاريخية `COM6 19200,E,7,2 Station 00` ليست capture.
- كوّن `SERIAL_HYPOTHESES.md`: Host Link/SYSWAY وهل يوجد NT Link/FINS أو بروتوكول خاص؟ أدلة معاكسة لكل فرضية.
- إذا توفر trace محفوظ من Serial (التقاط غير متداخل تم بإشراف مهندس الموقع) حلل request/response length, prefix, address, checksum/FCS, end codes, retry/timeouts, sequence/timing, reads vs writes. وثّق binary hex وسياق الاستجابة ولا تنتج payloads للكتابة على المعدات.
- لا تحاول فتح COM6 بالتوازي مع البرنامج القديم؛ لا تستخدم port splitter افتراضي أو bridging على خط التحكم الحي أو USBPcap دون موافقة واختبار عزل مناسبين.
- مخرجات: `PROTOCOL_SPEC_EVIDENCE.md`, `FRAME_SAMPLES_READONLY.csv`, `TIMING_PROFILE.md`, `SERIAL_UNVERIFIED_FIELDS.csv`, `SIMULATOR_CONTRACT.json`.

## المرحلة 6 — الخلاط الملغى، أخطر نقطة
- أجرِ `Mixer Deactivation Forensics` عبر مسارات متوازية: هل تغير EXE الحالي (hash/version)؟ هل تغير DBF/INI؟ هل تغير Ladder المحمّل؟ هل تغير HMI أو الأسلاك؟
- لا تعتبر `[Mikser] Start=N` أو `SYSBIT.AKTIF=F` دليلًا على منطق تعطيل الخلاط؛ فسّر بواسطة code/trace/PLC current only.
- عرّف جميع أوامر/حساسات/توقيتات/مخارج الخلاط والأبواب ومراقبة interlocks، مع تصنيف unknown.
- ارسم **الحالة الحالية المطلوبة للتحقق** بدل افتراض مسار تصريف خرسانة: مصدر كل مادة، حالات المعدات الموجودة/المعطلة، شروط أمان الإيقاف؛ على مهندس المجبل اعتمادها ميدانيًا.
- النسخة الجديدة يجب أن تبقى في `SIMULATION_ONLY`، و`MIXER_OUT_OF_SERVICE_UNVERIFIED` حتى يتحقق أصحاب الصلاحية من الحالة. لا تصمم أي bypass أو حركة معدات تعتمد على التخمين.
- مخرجات: `MIXER_DISABLE_EVIDENCE_MATRIX.csv`, `CURRENT_PROCESS_GAPS.md`, `SAFETY_CRITICAL_TAGS.csv`, `SITE_CONFIRMATION_CHECKLIST.md`.

## المرحلة 7 — إعادة البناء (تصميم فقط)
- C# / .NET 10 / WPF + MVVM + SQLite؛ فصل Domain/Application/Infrastructure/PLC Protocol/Simulator/Presentation.
- اتصال async مع retries مضبوطة للقراءة فقط، timeouts، back-pressure، counters، telemetry، heartbeat، ثبات الواجهة، logs وحالة الارتباط، وقاعدة بيانات معاملات production فيها idempotency والعزل.
- State machine للصبة محاكاة فقط، ولا تشغّل مخرجات حقيقية.
- Acceptance: اختبارات parity مع تشغيل البرنامج القديم من traces فقط، توافق الوصفات، حسابات الأوزان، ضمان أن وضع Mixer Disabled مستمر، rollback، ومصفوفة ترخيص/صلاحيات.
- لا تقل '100% متوافق' إلا بعد الاختبارات التشغيلية المعتمدة على منصة اختبار آمنة، ثم مراجعة الموقع.

## آلية الإثبات والانضباط
أنشئ `EVIDENCE_LEDGER.csv` بأعمدة:
`claim_id, subsystem, claim, status, source_file, sha256, byte_offset_or_record_or_rung, evidence_excerpt, tool, tool_version, alternative_explanation, validation_needed, safety_impact`.

مستويات: `VERIFIED_FILE`, `CORROBORATED`, `HYPOTHESIS`, `UNKNOWN`, `CONTRADICTED`. عدم توفر أداة/معلومة أمر طبيعي؛ سجل ذلك ولا تخترع دوالًا أو أوامر.

ابدأ بإخراج ملف `00_READINESS_AND_GAPS.md` خلال مسح أولي للأرشيف، ثم تحقق من توافر الأدوات، ثم نفّذ التحليل وفق ترتيب المخاطر. لا تتوقف لمجرد إخفاق أداة واحدة. لا تثبّت أو تشغّل كودًا خارجيًا غير مفحوص في بيئة مرتبطة بالمجبل.

## تسليم إلزامي
1. `EXECUTIVE_FORENSIC_REPORT_AR.md` بفصل المثبت والمحتمل والمجهول.
2. `FULL_SOURCE_INVENTORY.csv`, `EVIDENCE_LEDGER.csv`, `EXE_ANALYSIS.md`.
3. `DB_SCHEMA.csv`, `DATABASE_ENTITY_RELATIONSHIPS.md`, `FUNCTIONAL_SPEC.md`.
4. `CXP_COMPARISON.md`, `PLC_REGISTER_MAP.csv`, `PLC_CROSS_REFERENCES.csv`.
5. `UI_SCREEN_CATALOG.csv`, `HMI_SCREEN_MAP.md`, `REPORT_CATALOG.csv`.
6. `PROTOCOL_SPEC_EVIDENCE.md`, `SERIAL_TEST_FIXTURES_READONLY/`.
7. `MIXER_DISABLE_FORENSIC.md`, `HIGH_RISK_UNKNOWNS.md`, `NO_DEPLOY_CHECKLIST.md`.
8. `WPF_MODERNIZATION_SPEC.md`, `SQLITE_SCHEMA_DRAFT.sql`, `SIMULATION_TEST_PLAN.md`.
9. `GAPS_AND_REQUESTS.md` يحدد المعلومات التي تحتاج رفعها من جهاز المجبل بحرص (صور/تصدير read-only) دون تعديل نظامه.

النتيجة المطلوبة تقرير عميق قابل للمراجعة لا مجرد وصف متوقع للعمليات. لا تعتبر نجاح التحليل الثابت إذنًا بنشر نظام تحكم جديد.
