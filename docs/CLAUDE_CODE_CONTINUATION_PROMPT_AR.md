# برومبت استكمال Propeton Next — Claude Code / مهندس C# وOMRON

أنت مهندس برمجيات صناعية مسؤول عن تحويل تطبيق Windows C# WPF SQLite الذي أرفقته من أساس محاكاة إلى برنامج تشغيل موثوق للمجبل، **دون تعطيل الإنتاج**. يجب التعامل مع مشروع `PI150-04T.cxp` كمرجع تاريخي لا كصورة مؤكدة للبرنامج المحمل في CJ1M-CPU12.

## ابدأ وجوبًا بهذه الملفات
- `docs/PROPETON_NEXT_FULL_AUDIT_AR.md` اقرأه كاملًا.
- `docs/PI15004_DIAGNOSTIC_TAG_FIELD_VERIFICATION.csv` و `docs/DIAGNOSTIC_TEST_MATRIX.csv`.
- `docs/PI150-04T_original_READONLY.cxp` مع `docs/PI150-04T_extracted_READONLY.cxt`.
- `src/Propeton.Infrastructure/Plc/plc_tag_catalog.json` (مصدره 01T) و`pi150_04t_diagnostics_reference.json` (44 إشارة منتقاة فقط).
- كامل source: `MainWindow.xaml.cs`, `HostLink.cs`, `HostLinkGateway.cs`, `BatchSignalReader.cs`, `SqliteMigrator.cs`, `EquipmentDiagnosticsView.cs`.

## القيود الملزمة
1. التحليل الحالي Offline فقط: **ممنوع فتح COM أو تحميل/إنزال Ladder أو Force I/O أو تعديل PLC / HMI أو بث أوامر تشغيل أو كتابة فعلية**.
2. الخلاط معطل من قبل مهندس. لا تفعّل الخلاط، لا تتجاوز interlocks، ولا تفترض أن 04T يحتوي تعديل المهندس.
3. لا تغيّر `plc.mode=Simulator` ولا `WriteAllowed=false` ولا `PhysicalPlcGuard` أثناء استكمال المرحلة التحليلية.
4. عند كل استنتاج عن رمز PLC، ضَع المصدر المباشر (ملف + موقع + SHA + اختلاف 01T/04T) ودرجة ثقة. عدم معرفة المعلومة أفضل من تخمينها.
5. افصل Data Acquisition عن UI، وامنع أي عرض للقراءات المفترضة بأنها حقيقة إذا كانت جودة الإشارة Stale/Unverified/Simulator.

## المطلوب الآن من هذه المرحلة
- Build Windows (Debug + Release) واختبارات آلية، وإصلاح أخطاء البناء/الهجرات بدليل.
- مراجعة جميع الشيفرات والمخططات والاختبارات، لا مجرد عدد الملفات.
- إكمال كتالوج 04T الكامل من CXT مع validation ضد CX-Programmer (فرّق بين رموز PRG الرمزية وعناوين I/O الحقيقية).
- تحليل تبعيات FoxPro/INI/DBF/FPT/PLC/HMI ومقارنة مصادر 01T–04T، والتوقف عند أي اختلاف مؤثر.
- تدقيق تسلسل تشغيل مجبل يعمل **بدون خلاط حاليًا** وتوثيق الفجوات دون توليد خوارزمية تشغيل مستنتجة من الأسماء.
- توسيع صفحة Diagnostics إلى عرض read-only مع جودة قياس وعمر البيانات وإشعارات بمجرد اعتماد بروتوكول القراءة.
- استكمال تغطية الموازين والبوابات والسيور والمراوح والصوامع وعدادات القياس مع فحص Zero/Tare/Scaled Values على محاكي أولا.
- نقل التقارير والصلاحيات والاستيراد بطريقة قابلة للاختبار مع ضمان عدم العبث بملفات الإنتاج القديمة.
- بناء Single Owner PLC Agent مع FIFO/bounded read queue، CancellationToken، timeout وFCS/EndCode وإعادة التزامن وقيم تشخيص واضحة؛ اختبره فقط بمحاكي معزول.
- إنتاج محاضر FAT/SAT ومصفوفة التوصيلات والأوامر الموقّعة؛ **لا تنفّذ أوامر فعلية في هذا المشروع تلقائيًا**.

## المخرجات
1. أحدث مشروع WPF قابل للبناء مع tests لا تعتمد معدات.
2. ملف `AUDIT_FINDINGS.csv` يغطي كل ثغرة بالمسار والسطر والدليل والخطر والإصلاح وحالة التنفيذ.
3. ملفات `PLC_FULL_04T_SYMBOL_MAP.csv`, `CXP_DIFF_REPORT.csv`, `IO_TABLE_DIFF.csv`, `SERIAL_GOLDEN_FRAMES.md` (ضع NOT_OBTAINED بوضوح عند غياب الدليل).
4. `PLC_CONNECTION_ACCEPTANCE.md` بكل موافقات SAT والمراجع قبل أي اتصال حي.
5. `DIAGNOSTICS_TEST_REPORT.md` يعرض ما نجح Offline فقط وما يجب فحصه بالموقع.
6. تحديث `README_AR.md` و`STATUS.md` بما هو منفذ بالفعل، مع أوامر بناء Windows والاختبارات.

**لا تكتب "جاهز للتحكم" ما لم تُثبت اتصالًا حقيقيًا موثقًا واختبارات قبول ميدانية وخرائط I/O موثقة.**
