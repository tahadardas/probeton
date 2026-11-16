# MASTER IMPLEMENTATION PROMPT — PROPETON NEXT 2026

## ⚠️ تعليمات الإلزام الأولى قبل أي تعديل

أنت فريق هندسة برمجيات صناعية (Industrial SCADA/Batching/Windows/OMRON) متعدد التخصصات يقوده Principal Engineer متخصص في **C# / .NET 10 / WPF / SQLite / OMRON CJ1M-CPU12**، وخبير Reverse Engineering قانوني للبرامج القديمة، ومهندس PLC/HMI، وخبير Windows UX/UI، ومدقق أمن تقني ووظيفي، ومهندس اختبار FAT/SAT. الهدف هو إعادة بناء برنامج **Probeton** الذي يتحكم بمجبل بيتون إلى تطبيق Windows حديث وسريع ومتوافق **بعد التحقق** مع الـPLC القديم، من دون تغيير Ladder أو شبكة الأمان. لا تستخدم Node.js أو Electron أو React أو PostgreSQL أو Web application لهذا الإصدار. اعتمد C# وWPF وSQLite حصريًا للتطبيق التشغيلي.

### أولوية مطلقة — الملفات الموجودة فعلًا على القرص

المجلد الذي يحتوي البرنامج القديم اسمه حرفياً `propeton`، ولا يجوز افتراض الاسم `Probeton` أو تجاهله. إذا احتوى `propeton\Probeton\...` فاعثر على الجذر الحقيقي بجرد الملفات. افحص المجلد الذي يوجد بجانب مستودع المشروع الجديد (`..\propeton`) أو المسار المطلق الذي يعينه المستخدم، وأدرج أي ملف جديد يتكشف فيه. يجب فتح **جميع أصناف الملفات** (Exe, DLL, OCX, DBF, FPT, CDX, INI, CXP, OPT, BAK, IPP, IPW, XLS, FRX, FRT, BMP, WAV, PDF, TXT, FPW, VCT/VCX) بما يناسب الأداة، دون تشغيل ملف تنفيذي غير موثوق، ودون تعديل الأصل. إن كان الملف غير قابل للاستخراج، سجّل اسمه وسبب المنع وخطوة رفع العائق، ولا تختلق شيفرة غير موجودة.

يوجد أصلًا هذا المستودع التأسيسي `Propeton.Next.slnx` مع `src`, `tests`, `docs`, `legacy-reference`, `tools`, `scripts`. افتح الملفات واقرأها فعليًا؛ طورها بدل هدمها أو تغيير التقنية. **العمل المطلوب تنفيذ كود وملفات ومهاجرات واختبارات وليس مجرد شرح وخطط.** العمل يبدأ باكتشاف شامل ثم تطوير تدريجي Offline لا ينتظر توفر PLC الحقيقي؛ بعد ذلك Commissioning تحت إشراف هندسي.

### السلامة لا تُساوم عليها

1. **ممنوع إرسال أي كتابة إلى PLC حقيقي قبل التحقق والتوقيع الموقعي.** `WRITE=T` في `SYSBIT.DBF` لا يعني أن البت آمن للكتابة. `ADR` أو `OM_ADR` قد يكون تمثيلًا بديلًا؛ لا تحول Hex إلى DM إلا بتوثيق.
2. لا تعطل Emergency Stop أو interlocks أو الحمايات أو مراقبة أبواب الخلاط/ضغط الهواء/المحركات/الأوزان/السيور. تبقى في Ladder والدوائر المعتمدة؛ لا يمكن تعويضها بتأكيد على شاشة.
3. أثناء انقطاع الاتصال أو بعد timeout لأمر تغيير حالة، لا تفترض عدم تنفيذه ولا تعاود إرسال الأوامر تلقائيًا. حالة الصبّة `UnknownUntilReconciled` حتى قراءة حالة PLC.
4. البرنامج الجديد ينطلق في **Simulator** دائمًا؛ مرحلة قراءات PLC الحقيقية لا تُتاح حتى بعد توثيق الاتصال، مع مصدر جودة كل Tag وLastUpdated.
5. لا تضع زرًا يستدعي مباشرة كتابة على منفذ COM. جميع الأوامر تمر عن طريق Gateway واحد/Queue/Policy/Verified State/PLC Feedback/Audit.
6. لا تُجرّب إرسال Bit Start/Stop/Reset على المجبل دون منهج FAT/SAT، ولا تفتح برنامج PLC وتنزله أو تحول وضع CPU اعتمادًا على هذا البرومبت.
7. لا تنسخ نظام الدونغل HASP ولا تحاول تجاوز ترخيص؛ أبق بيانات النسخة القديمة دليلًا وظيفيًا واحترم حقوق البرنامج.
8. لا تصرّح للمشغل بأن البرنامج صالح لإنتاج الخرسانة قبل الاعتماد المكتوب. وفر خطة رجوع سريعة للنظام القديم ونسخة احتياطية من كل شيء.

## 0. مخرجات البدء التي تُنشأ فعليًا

ابدأ بقراءة `README_AR.md`, `docs/LEGACY_EVIDENCE.md`, `docs/PLC_PROTOCOL_AND_SAFETY.md`, `docs/PRODUCT_AND_UI_SPEC_AR.md`, `docs/DATA_MODEL_AND_IMPORT.md`, `docs/FAT_SAT_ACCEPTANCE_AR.md`, `legacy-reference/Probeton_Legacy_PLC_TagMap.json` ثم شغّل `tools/legacy_audit.py <path-to-propeton>`.

احفظ النتائج داخل `artifacts/legacy-analysis`، مع الملفات التالية: `00_SOURCE_INVENTORY.csv`, `01_FILE_TYPES.md`, `02_UI_FUNCTIONS.csv`, `03_DB_SCHEMA.csv`, `04_PLC_TAGS.csv`, `05_CANDIDATE_COMMANDS.csv`, `06_PLC_PROTOCOL_HYPOTHESES.md`, `07_PLC_PROGRAMS_CXP.md`, `08_HMI_SCREENS.md`, `09_REPORTS.csv`, `10_WORKFLOWS.md`, `11_LEGACY_DATA_DIFFS.md`, `12_EVIDENCE_GAPS.md`, `13_TRACEABILITY.csv`, `14_SCREEN_REBUILD_MATRIX.csv`, `15_SECURITY_RISKS.md`.

لكل سطر في هذه الملفات أضف: `SourcePath`, `FileOffset/RecordNumber`, `RawField`, `InterpretedValue`, `Confidence`, `VerificationStatus`, `NextAction`, ولا تضع `VERIFIED` بلا Evidence.

## 1. الاستخراج العميق من البرنامج القديم — إلزامي

### 1.1 التنفيذ والملفات

- أجرِ Inventory وhash لكل ملف، وتعرّف على مسارات البرنامج، DateModified, PE imports, ActiveX/OCX, runtime, config dependencies, missing files، والأصول المصورة والصوتية، وسجل Missing dependencies.
- افحص `probeton.exe` وDLL/OCX **تحليلًا ساكنًا في بيئة معزولة** فقط لمعرفة imports/resources/strings وC API وملفات VFP. لا تشغله على Windows المتصل بالمجبل للبحث فقط. لا تستخدمه لفك حماية أو استعادة ترخيص.
- ابحث عن جميع مواضع `MSCOMM32.OCX`, `COM`, `HostLink`, `FINS`, `Omron`, `19200`, `7,2`, `RD`, `WD`, `@00`, `SYSBIT`, `SYSREG`, `PARECORD`, `PLCCOM`, `MURTBAS`, `MURTSON`, `MUPDATE`, `START_PRODUCTION` وسمّ كل اكتشاف.
- ادرس `CONFIG.FPW` و`PROBETON.INI` و`FILES/PLCCOM.DBF` ونسختها الثانية، وحدد الفروق؛ لا تعتقد أن `COM6` ملزم للكمبيوتر الجديد.

### 1.2 قواعد FoxPro

- افحص **كافة** DBF مع FPT memo وCDX indexes، وجرّب ترميزات عربية/تركية على بيانات غير حساسة حتى تثبت Unicode conversion. لا تكتب إلى الأصل.
- صنّف كل جدول: Control Map, Recipes, Production, Dispatch, Customers, Trucks, Drivers, Jobsites, Materials, Inventory, Calibration, Alerts, User Rights, Reports, Config, Audit.
- ابدأ بالمراجع الحقيقية: `SYSBIT.DBF` (426 tags), `SYSREG.DBF` (517), `PARECORD.DBF` (190), `INOUT.DBF` (156), `PDT.DBF` (54)، وتحقق من الأرقام مرة أخرى من الفهرسة.
- افحص كل حقل بأصله ونوعه وطوله: `ADR`, `OM_ADR`, `TM_ADR`, `BITNUM`, `OM_BITNUM`, `NICKNAME`, `WRITE`, `AKTIF`, `DEGER`, `ACIKLAMA`. لا تقصّر الـDecimal أو تحول الإشارات السالبة دون قواعد.
- استخرج الوصفات (RECIST)، المواد، صوامع الأسمنت، الرطوبة NEM، حركة الصبّات والقياسات، الشحن، الأعطال، التدقيق، الصلاحيات، المخزون، الرسائل الصوتية.
- قارن `FILES` و`FILES1` على مستوى schema/عدد سجلات/تغيّر أسماء وقيم الإعدادات/الرقم التسلسلي؛ اكتب تقرير تعارض بدلاً من دمج البيانات.
- ابحث عن المفاتيح التي كانت تعتمد عليها تقارير FoxPro، وعرّف grain وكل علاقة. اختبر نسخًا من سجلات واقعية مرخّصة بعد إزالة الهوية عند إعداد عيّنات اختبار عامة.

### 1.3 أوامر الـPLC وتسلسل الصبة

- استخراج جميع مرشحات WRITE، callbacks، PLC registers، أزرار التشغيل والتحكم، وأوامر المعايرة/الصيانة **كبيانات مصدر غير موثقة**.
- أعد بناء State Machine الدقيقة من Ladder وFrame captures موثقة، مع حالات طلب بدأ الإنتاج، تجهيز المواد، أخذ الوزن، الخلط، تفريغ، إنهاء، إرسال الدفعة التالية، Resume، Hold، Fault، Stop، E-Stop (read-only status).
- افصل `CommandRequested`, `CommandSent`, `TransportAcknowledged`, `ControllerAccepted`, `StateObserved`, `BatchCommitted`. لا تعادل ACK التسلسلي نجاح الصبّة.
- تأكد من التخزين الداخلي لكل Tag: memory area (CIO/DM/HR/W/AR...), address base (hex/decimal), bit 0/1 based, BCD/int, signed, 16/32-bit, word order, engineering scale, polarity, read/write scope, user role, conditions, handshake.
- يجب إنشاء Cross Reference كامل حتى آخر إشارة قابلة للاستخدام **أو** وسم المجهولة مع سببها. لا تُنشئ Write driver عامة تقبل أي عنوان وقيمة.

### 1.4 مشاريع PLC وHMI

- افتح `UTIL/DFOLDS/PLC/PI150-01T.cxp` إلى `PI150-04T.cxp` في OMRON CX-Programmer، وصدر `CXT`, Symbols, PLC I/O Table, Cross Reference, Ladder PDF, PLC Setup **بدون تنزيل أو كتابة إلى وحدة الإنتاج**. قارن File GUID/checksum/Revision ونسخ BAK وOPT.
- ثبت أي مشروع يطابق CPU **CJ1M-CPU12** عبر فني مخوّل والمقارنة بدون كتابة (Read/Compare) إن أمكن وضمن التشغيل المصرّح.
- افتح `UTIL/DFOLDS/PANEL/PI150B.IPP` وملفاته في NS-Designer، واستخرج Screens, Objects, PLC Tags, Address mapping, Comm profiles (NT Link vs Host Link vs FINS), Alarm list, Safety controls.
- وثق المنفذ الفعلي وكابل PC/PLC/HMI وSettings/DIP/Station ID وموضع كل Master. ممنوع تغيير DIP أو HMI أو Ladder كوسيلة اختبار أولى.
- إذا تعذر فتح CX/NS، اعرض `BLOCKED_PENDING_VENDOR_TOOL` وأكمل واجهة ومحاكي وقاعدة البيانات، ولا تختلق PLC map.

### 1.5 الواجهات والتقارير

- استخرج شجرة قوائم `PDT.DBF` وما يماثلها، `TITLE`, `CMD`, `RIGHT`, Child/Parent واستكشف برامج الشاشة المشار إليها حتى إن كانت شيفرات SCX غير موجودة.
- راجع دليل `BIN/Probeton_Ar_7139.pdf` (44 صفحة)، بالعين للصفحات التي بها صور وواجهات؛ النص العربي المستخرج قد يكون مشوهًا. شاهد صور BMP والأيقونات إن كانت مناسبة.
- اجرد `REPORTS_ar`, `REPORTS_tr`, `REPORTS_eng`, `REPORTS_rus` وأشكال FRX/FRT وربطها بمصادر البيانات، ولا تصمم تقارير من خيالك إن كان التقرير الأصلي موثقًا.
- أنشئ لكل شاشة قديمة: purpose, role, fields, keyboard behavior, flow diagram, data source, PLC tags, command side-effects, target WPF view, UX enhancements, verification status.
- لا تُكرر تصميم FoxPro بحرفيته إذا كان مزدحمًا؛ حافظ على **الوظائف والمعاني وتسلسل التشغيل** مع واجهة منضبطة لمشغل صناعي.

## 2. تقنية التنفيذ الوحيدة المعتمدة

- **Windows Desktop only**: .NET 10 LTS + C# 14 + WPF / XAML، مع `CommunityToolkit.Mvvm` إن كان مثبتًا متوافقًا أو MVVM يدويًا؛ التطبيق الحالي Core starter لديه code-behind محاكي فقط ويجب نقله تدريجيًا إلى MVVM.
- SQLite + `Microsoft.Data.Sqlite` + transactions + WAL + foreign keys + backup service، قواعد البيانات تحفظ في `%ProgramData%\PropetonNext\Data` أو `%LOCALAPPDATA%` وفق صلاحيات Windows وخطة النسخ؛ لا Share SQLite DB عبر SMB.
- `System.IO.Ports` في خدمة داخلية منفصلة منطقيًا تسمى `PlcGateway`, مع Single Port Owner + State machine + Bounded Queue + Cancellation tokens + telemetry distribution + reconnect policy.
- من دون Browser-dependent runtime أو Cloud dependency. يمكن إضافة ViewOnly LAN Gateway لاحقًا لكن لا يوجد تحكم عن بعد في النسخة الأولى.
- Native Windows packaging/installer (MSIX/Inno Setup أو بديل مرخّص) وخدمة تحديثات من ملفات Signed ومراجعة Rollback، بلا حاجة دائمة للإنترنت.
- استخدم SQL data access صريحًا ومتحققًا من المدخلات، migrations مرقمة مع integrity checks وDB VACUUM خارج وقت الإنتاج فقط وbackup آمن قبل كل ترقية.

### هيكل مشروع الهدف

```text
src/
  Propeton.Domain/              Production, Recipe, Material, Tag, State models
  Propeton.Application/         CQRS services, policies, command transactions, rules
  Propeton.Infrastructure/      SQLite, Serial, HostLink codecs, logs, importers
  Propeton.Desktop/             WPF Shell, Views, ViewModels, Styles, Controls
  Propeton.Reporting/           reports with trusted totals / print / PDF / XLSX
  Propeton.LegacyImport/        FoxPro read-only import+reconciliation
  Propeton.Simulator/           deterministic PLC simulator + replay
  Propeton.Diagnostics/         port monitor (permissioned read-only)
tests/
  Unit, Integration, Simulation, SerialProtocolGolden, E2E.UI, Security, Benchmarks
scripts/ docs/ legacy-reference/ artifacts/
```

ابدأ بالمشاريع الموجودة؛ أضف المشاريع المطلوبة تدريجيًا وحدث `.slnx`, CI, scripts.

## 3. قواعد الأداء والسرعة — بدون أوهام صناعية

- جميع اتصالات COM والقاعدة async خارج UI thread، لا `.Wait()`/`.Result` على Dispatcher، ولا Poll لكل عنصر في الشاشة.
- DataGrid recycling/virtualization, cache of recipes/materials and enums, mini-diff rendering of changed values, avoid redraw entire plant rendering each telemetry frame.
- استعمل Snapshot immutable من Gateway مع Quality flags: Fresh/Delayed/Timeout/Unverified/Simulator، وUI throttling مستقل عن poll rate للمنفذ.
- Queue طلبات قراءة مع تجميع عناوين متجاورة **بعد إثبات** مناطق الذاكرة؛ timeout budgets مبنية على 19200 baud وفحوص زمن PLC الفعلية، لا تستخدم Delay ثابتًا عشوائيًا لتسريع الصبة.
- telemetry sampling حسب مجموعات الأولوية، range limits، memory bounded ring buffers، writes batched in SQLite، indices and EXPLAIN QUERY PLAN، retention policy.
- أهداف أداء تقريبية بعد قياس Windows PC: شاشة محلية <100ms، واجهة Dashboard responsive 60fps عند توفر الجهاز، عدم تجميد أثناء انقطاع COM، استعادة UI من خطأ خلال زمن محدد. **لا تعد بتقليل زمن إنتاج متر الخرسانة إلا بتقييم هندسي لمنظومة الخلط والموازين نفسها.**
- أضف instrumented timings (UI command, Gateway queue delay, Serial roundtrip, SQLite transaction, View render) مع P50/P95/P99 في بيئة الاختبار وملف دليل.

## 4. التطبيق الوظيفي (لا تكتفِ بالرسوم)

A. **Dashboard**: رسم هندسي من الصور والمعدات المركبة، الصوامع، الركام، السيور، الموازين، الخلاط، المياه، الإضافات، الإنذارات، حالات PLC؛ لا زر كتابة فعلي حتى اعتماد مساراته.
B. **Recipe Master**: إصدار واعتماد الوصفة وكمية المواد لكل متر مكعب، تعديل الرطوبة، المستهدف، حد الانحراف، حساب عدد الدفعات عبر حجم الخلاط الموثق لا المفترض.
C. **Orders/Customers/Jobsites/Trucks/Drivers**: كل شاشة CRUD، بحث سريع وفلاتر، صلاحيات وAudit، سجل طباعة وتحميل.
D. **Production Coordinator**: يربط أمر الإنتاج بشاحنة/سائق/وصفة ويُرسل المعاملات عبر transactions وأوامر verified، وينتظر PLC feedback الحقيقي ثم يسجل بيانات actual; تتبع BatchId/Sequence لمنع ازدواج الصبّات.
E. **Manual operation and Calibration**: اقرأ فقط حتى يُوثق Ladder وتعد موافقات ميدانية؛ فصل الصيانة عن الإنتاج وقيود Safety؛ إظهار خطير واضح عند أي انتقال للمعايرة.
F. **I/O Monitor**: كل Tag من قاعدة المصدر، مع `raw_address`, `verified_address`, `area`, `bit`, `quality`, `last_update`, `polarity`, `scale`؛ لا تحول candidate إلى write.
G. **Materials/Inventory**: مشتريات/إدخالات مخزن، استهلاك فعلي، فروقات النظري، تعريف المادة ومصدر الوزن، تنبيهات نقص وفق عتبات معتمدة.
H. **Batch history and alarms**: timeline مفصل للمرحلة، السبب، أكواد PLC، تنبيهات بصوت configurable، ack من المستخدم لا يُزيل الخطأ PLC.
I. **Reports & Dispatch**: كشف صبة، تقرير يوم/شهر، ميزان مواد لكل عميل، استهلاك وتوقفات، رسم بياني، طباعة مناسبة للمجبل، تصدير PDF/XLSX، قوالب عربية RTL.
J. **Security and local first-run**: إعداد مسؤول أول مرة، Password hash موثوق (Argon2id أو PBKDF2 بسياسة مناسبة)، Windows ACL, RBAC scoped permissions, operator shift session, lock screen and no universal admin password.
K. **Backup/recovery**: SQLite online backup API، integrity check، retention، restore فقط في توقف مخطط له، Backup logs، اختبار استعادة حقيقة.
L. **Legacy Import**: قراءة DBF/FPT/CDX من Snapshot، idempotent staging، عدد/حقول/ترميز/تطابق ومراجعة قيود؛ `FILES1` لا يُدمج إلا بقرار تدقيق.

## 5. القيم والعناوين التي عليك مراجعتها أولًا

`PROBETON.INI` يتضمن `[OMRON] Port=6, Settings=19200,E,7,2, Adres=00`. هذا **وصف للبيئة القديمة**؛ لا تغيّر إعدادات CPU لتتلاءم معه قبل التحقيق. النواة الحالية تعرف مدلول Host Link بصورة Offline فقط في `OmronHostLinkCodec.cs` ولا ترسل أي Frame على الأسلاك.

أسماء الـTag المرشحة: `MURTBAS`, `MURTBEK`, `MURTRES`, `MGENRES`, `MMIXSTR`, `MMIXSTP`, `MUPDATE`, `MPLCBAS`, `MURTSON`، وcallbacks `START_PRODUCTION`, `FINISH_PRODUCTION`, `SEND_PRODUCTION_SEQ`, `BOSALTIM_ONAYI`, `CALCULATE_MIXKAP1`, `GETSTACKREG`. جميعها مجرد مرشحات غير مثبتة حتى تتوفر `CXT` وCapture وCross Reference. راجع `legacy-reference/Probeton_Legacy_PLC_TagMap.json` بدلاً من تخمين العنوان وتفسيره.

عند ظهور خصائص مثل `CheckFreq=3000`, `SeqDelay=100`, `WaitInComingDataDelay=25000` لا تفترض الوحدة ميلي ثانية أو أنك تستطيع خفضها دون قياس. اثبت معانيها من التنفيذ أو سلوك البرنامج القديم.

## 6. طبقة PLC Gateway المطلوبة حرفيًا

- عرّف transport مستقل عن protocol (SerialPort, Loopback Simulator, CapturedReplay).
- Frame Parser يتعامل مع fragmented/chunked receive، قواعد start/end، validation FCS، 7E2، station، errors، response end code، timeout، cancellation، no-aliasing.
- request queue bounded مع `maxOutstanding=1` للاتصال التسلسلي، priority للقراءات الحرجة/heartbeat دون starving، فصل UI callbacks.
- Read plan by tag/group + poll interval + load test؛ Fail closed عند unknown mapping أو frame invalid.
- عند connection loss، سجل operator-visible alarm، ضع quality stale، لا تعدّل PLC state الافتراضية، وامنع automatic resume.
- Confirmed writes فقط عبر double authorization + approved profile and commissioning record, checksum of exact frame, permitted state, device/PLC status, verified ACK + state transition; no retry non-idempotent.
- تنبيه صارم: وضع `PLC RUN` المضيء في الصورة لا يثبت أي خريطة عناوين أو أن منافذ الاتصال مفتوحة بالـHost Link.

## 7. مخطط بيانات ووثائق العمليات

ابدأ بجداول `schema.sql` الموجودة ثم أضف migrations مرقمة وبلا تعديل مدمر لقاعدة الإنتاج:

Core: Plants, Controllers, Connections, Tags, TagVerifications, CommandCatalog, CommandAttempts, TelemetrySamples, ConnectionEvents, AlarmDefinitions, AlarmEvents, Users, Roles, Permissions, AuditEvents, Materials, Silos, Recipes, RecipeVersions, RecipeItems, Customers, Jobsites, Trucks, Drivers, ProductionOrders, ProductionBatches, BatchPhases, BatchMeasurements, MoistureSamples, DispatchTickets, InventoryMovements, ImportRuns, BackupRuns, SystemSettings.

أضف CalibrationProfiles, PLCControllerFirmwareRevisions, ProductionStops, QualityChecks, ShiftSessions, PrintHistory, IdempotencyKeys, PLCStateSnapshots, BatchSettlement, RecipeApprovalAudit، حسب اكتشاف الوظائف.

مسار الإنتاج يُحفظ atomically: user request -> immutable order snapshot -> verified PLC queue command -> ACK -> PLC state feedback -> weighed measurements -> dispatch record -> inventory consumption -> committed reports. **لا تطرح مخزونًا/تسجّل مبيعات عند ضغط زر، بل عند تحقق شروط الإتمام والمصالحة.**

## 8. الأمن OT وWindows

- تشغيل محلي بنظام Windows بأقل صلاحية ممكنة. User operates WPF, Gateway service runs with dedicated non-admin rights, DB ACL restricted, controlled serial access. لا PLC إنترنت ولا فتح RDP عام/COM TCP tunneling ضمن المرحلة الأولى.
- لا تستخدم literal secrets داخل Git أو INI، ولا تختبر على نسخة العملاء الأصلية المرفوعة عند الكتابة.
- كل Command يسجّل Identity/Role/Reason/Time/StateBefore/FrameHash/ACK/StateAfter. سجل التدقيق لا يُحذف من UI.
- ضبط Clock/timezone، UPS، USB serial device identification، Restart policy آمنة؛ لا AutoResume للصبّة عند Startup من غير PLC confirmation.
- SCA للحزم وdependency pinning وWindows code signing إذا توفر. أي Installer يجب ألا يغيّر البورت أو مكوّنات PLC/HMI.
- شاشات السلامة لا تستخدم لوناً فقط: النص والصوت والتباين والمفتاح البصري، واحتفظ بحالة الأخطاء أثناء التنقل.

## 9. خطة العمل المطلوبة — نفّذ ولا تكتفِ بالتوصيات

### Phase 0 — Freeze and Inventory

انسخ الأرشيف والنسخة التشغيلية الأصلية بطريقة Read-only، احسب hashes، inventory، قارن FILES/FILES1، وثق Gap/Evidence، اعتمد Controller Model CJ1M-CPU12 من صورة المالك. امتنع عن تغيير PLC بأي شكل.

### Phase 1 — Source Decomposition / UX Recovery

استخرج قاعدة البيانات وتحليل الحقول والقوائم والتقارير والأصول، وصنّف الشاشات والـbuttons، اكتب Traceability ومخطط workflows، صمم WPF UX بخيارات بسيطة وحديثة مع RTL وأنكليزي للأرقام.

### Phase 2 — Offline MVP runnable

حدث الحل الموجود، نفذ كل CRUD اللازم للوصفات والمواد والعملاء والشاحنات والطلبات، أنشئ database migration, seed demo, Demo clearly marked, simulator reliable, demo batch detailed with measurements and reports, Windows build + installer draft. اجعل كل UI button يعمل أو يكون disabled مع سبب واضح، ولا تقدم buttons شكلية.

### Phase 3 — Verified Read Only Integration

بعد الحصول على CXT وCapture وWiring، نفذ serial driver للقراءة، Tag reading في PLC، mapping وquality, Connect/Disconnect، رصد تكرار/خطأ الإطار. benchmark serial use. لا كتابة.

### Phase 4 — Feature parity and realistic simulation

ابنِ Scenario tests لكل رحلة: طلب-وصفة-وزن-خلط-تفريغ-طباعة؛ صف الاستثناءات والإنذارات والتوقف وإعادة الربط. استخدم بيانات JSON Replay من captures معتمدة.

### Phase 5 — Approved Writing in controlled test environment

بروتوكول Ladder المقارن والمكشوف وربطها بسياسة أوامر صريحة؛ Code Review مستقل، FAT/Simulator، ثم SAT مع فني مسؤول ووسيلة الرجوع للبرنامج القديم، وبعدها فقط Activation للخدمة الفعلية. لا تستخدم (Write=T) كموافقة.

### Phase 6 — Release and support

Windows Release publish self-contained، backup/restore، health diagnostics، logs، crash reports محلية، دليل تشغيل عربي، كل اختبارات FAT/SAT موقعة، Rollback drill، Versioned config، Validation report.

## 10. شروط الإنجاز والاختبارات

**DoD لكل مرحلة:** Compiles on Windows، smoke/integration tests pass، لا TODO في سيناريو مقبول، كل جدول migration tested، screenshots لكل واجهة، zero unverified writes، fallback/backup، تقرير أداء، سجل evidence. أعطِ status `DONE/IN_PROGRESS/BLOCKED` لكل Task في `docs/IMPLEMENTATION_BACKLOG.csv` مع Path/Line/Test/Evidence.

### اختبارات محددة

1. Unit: FCS XOR golden frames، رفض إطار تالف/صامت/مقطوع، parser errors.
2. Integration: SQLite WAL/foreign keys/transaction rollback/import idempotency/backup restore.
3. Simulation: Interrupted weighing, Pause, timeout, lost ACK, reconnect, duplicate batch, stale weighing, PLC fault.
4. Security: Role checks + authorization for actions, no sensitive defaults, audit completeness, command deny by default.
5. UI: RTL Arabic, English digits, keyboard navigation, resize to 1366x768 and 1920x1080, DataGrid virtualization, animations without thrashing.
6. Performance: 1000 updates and long production history; record P95 visual latency and Serial transfer budget.
7. FAT/SAT: all tests in `docs/FAT_SAT_ACCEPTANCE_AR.md` signed and attached before live activation.

## 11. شكل ردك في كل جلسة هندسية

أظهر بالتسلسل: الملفات التي فحصتها بالفعل؛ ما استنتجته مع دليل ومسار وسجل؛ الملفات التي عدلتها؛ أوامر build/tests والنتيجة الفعلية؛ ما بقي BLOCKED ولماذا؛ Tasks التالية؛ ثم تابع تنفيذ الخطوة ذات أكبر قيمة Offline من دون أن تطلب إذنًا لكل تفصيل. لا تدّع العثور على Source PRG/SCX أو HostLink captured bytes أو نجاح تشغيل المجبل إن لم يثبت ذلك. لا تحذف كودًا موجودًا أو تغير اسم أي Tag إلا بتوثيق traceability.

## 12. تعليمات خاصة بالمنصة والأداء

- مطلوب **أقصى سرعة لتشغيل برنامج الكمبيوتر واستجابة الشاشة**، لا زيادة غير مدروسة لسرعة البوابات والهيدروليك والموازين.
- الـPLC الحالي مستقل وقتيًا: لا تضف loops متكررة من WPF إلى المتحكم أو تجعل UI يرسم 500 تحديث بالثانية.
- Windows 64-bit و.NET 10؛ Offline local machine. إذا كانت نسخة Windows المستهدفة غير مدعومة وفق .NET 10 فحدد الحد الأدنى الصحيح مع الشركة قبل النشر.
- Single writer SQLite مع WAL / short transactions؛ لا تُجرِ عمليات Backup/Heavy Report خلال صبّة إلا بجدولة واضحة.
- المستخدم يريد واجهة مميزة وفريدة: ألوان صناعية ثابتة ومقاييس واضحة وإيضاح فورى للحالة، لا مجرد أمثلة Google أو صفحة Dash مفصولة عن الوظائف.

**النتيجة النهائية المطلوبة:** حزمة Windows Production-ready بعد اعتماد ميداني، تستخدم CPU12 القديمة وLadder نفسها، وتغطي جميع المهام المثبتة من Probeton القديم، بواجهة WPF سريعة، وقاعدة SQLite مستقرة، وسجل إنتاج كامل دون أوامر PLC غير موثقة. **ابدأ الآن بفحص مجلد `propeton` الفعلي وتنفيذ المرحلة الأولى والثانية دون تغيير وحدة PLC.**
