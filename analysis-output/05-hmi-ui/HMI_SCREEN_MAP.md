# خريطة HMI (NS، `PI150B.IPP` + 131 ملف IPW)

- جهاز: سلسلة `NS10-TV0X-V1` (نص UTF-16 في IPP)، برنامج تشغيل `OMRONR.DLL`. الصيغة ثنائية مملوكة لـNS-Designer؛ **لم تُفكّ** (BLOCKED). المُستخرج: سلاسل UTF-16 ASCII فقط (9761 سلسلة، `HMI_UTF16_STRINGS.csv`) — تفقد الحروف التركية الخاصة (İ، Ş…) لذا الأسماء مبتورة ("KSER" = MİKSER).
- صفحات متعلقة بالخلاط (سلاسل فقط، دون أزرار/عناوين): `PNLPG002` (MIKSER1.BMP، mikserd1.bmp، TMIXER2.BMP)، `PNLPG00D` (إنذارات الحرارة)، `PNLPG00E` (مؤشرات "KAPAK AÇIK/KAPALI" للخلاط 1 و2)، `PNLPG00F` ("KAPAK SEÇİMİ" لـ1 و2).
- لا تُستنتج عناوين الأزرار/الكلمات من هذه الملفات؛ المطلوب تصدير NS-Designer (Print/Export) أو لقطات. الحالة: PARTIAL.
- شاشات برنامج FoxPro: 54 بندًا في `PDT.DBF`، ونماذج SCX غير متاحة (3 ملفات SCX مترجمة موجودة في المجلد لم تُحلَّل هنا) — `artifacts/legacy-analysis/02_UI_FUNCTIONS.csv`.
