# أدلة البروتوكول — لا يوجد Trace؛ كل ما يلي فرضيات

| # | الادعاء | الدليل | الدرجة |
|---|---|---|---|
| P1 | INI التاريخي: `[OMRON] Port=6 Settings=19200,E,7,2 Adres=00 CheckFreq=3000 DelayBeforeStart=100 SeqDelay=100 WaitInComingDataDelay=25000 InBufferSize=16384 OutBufferSize=8192 Status=ACTIVE` (PROBETON.INI سطور 62–70). الـINI يحوي أيضًا أقسام Siemens/KOYO/GE/TM — البرنامج متعدد المتحكمات | PROBETON.INI | VERIFIED_FILE (أنها في الملف) |
| P2 | إعداد البرمجة في CXP: `NET:SYSWAY; FRAME:540; TMO:2000; 19200 Even 7,2` (COM1/COM5) — نفس معاملات الخط 19200/E/7/2 | `PLC_SETTINGS_IOTABLE_SUMMARY.json` | VERIFIED_FILE؛ تطابقه مع EXE = HYPOTHESIS |
| P3 | EXE يستخدم Host Link/SYSWAY (C-mode) عبر MSCOMM32 | تطابق المعاملات + وجود OCX | HYPOTHESIS (قوية الاحتمال، غير مثبتة) |
| P4 | عناوين: DM (SYSBIT.OM_ADR لصفوف بلا بت) وCIO bit = word, 16−OM_BITNUM | تطابق 258/258 على رموز مسماة (`tools/tag_crosscheck.py`) | CORROBORATED (للعنوان في الـPLC)؛ مسار الإرسال UNKNOWN |
| P5 | إطارات الطلب/الرد، FCS، end codes، التوقيت، إعادة المحاولة | لا شيء | UNKNOWN |
| P6 | تعارض: `WAIT…Delay=25000` مقابل 1500000 في أقسام أخرى؛ وحدة الزمن غير معروفة | INI | UNKNOWN |

حدود: لا فتح COM6، لا Splitter، لا USBPcap. أي تحقق إطارات يجري بالتقاط سلبي بإشراف الموقع ثم يُحلَّل Offline، ثم Golden tests للقراءة فقط في `tests/`. لا حقول كتابة في المحاكي.
