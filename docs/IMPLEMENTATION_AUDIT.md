# تدقيق التنفيذ — Propeton Next (مرجع PLC: PI150-04T)
الحالات: IMPLEMENTED / PARTIAL / SIMULATOR / MISSING / FIELD_REQUIRED

| الوظيفة | الحالة | ملاحظة |
|---|---|---|
| كتالوج وسوم 04T (2208 وسم) من CXT، قابل لإعادة التوليد | IMPLEMENTED | `tools/gen_catalog_04t.py`، تطابق بايت-ببايت |
| تتبع Ladder (قراءة/كتابة بت/كلمة) وملفات `artifacts/PI15004_*` | IMPLEMENTED | `tools/plc_trace_04t.py`, `gen_docs_04t.py` |
| ترميز Host Link (RR/RL/RH/RD) وFCS | IMPLEMENTED | قراءة فقط |
| قناة سيريال حقيقية على PLC (قراءة + كتابة WD مقيّدة، طابور متسلسل) | IMPLEMENTED / FIELD_REQUIRED | تُختبر ضد منفذ وهمي؛ لم تُجرَّب على عتاد |
| مراقبة حية (Path A) على PLC حقيقي | IMPLEMENTED / FIELD_REQUIRED | بلا محاكي في الواجهة |
| آلة حالة الدفعة (+Completed، UnknownUntilReconciled) | IMPLEMENTED | اختبارات دخان |
| طبقة الأوامر (سجل أسماء، منسّق، idempotency، تدقيق DB) | IMPLEMENTED | لا عناوين حرة؛ LIVE مغلق |
| تنفيذ أوامر على PLC حقيقي | IMPLEMENTED | `HostLinkCommandExecutor` بعد اعتماد المهندس (DB trigger باقٍ) |
| نافذة اختيار الخلطة وبدء الإنتاج | IMPLEMENTED | `live_batches`؛ تنزيل أوزان الوصفة إلى PLC = MISSING (عناوين غير مثبتة) |
| مركز الاختبارات (Offline / Readback / Engineer-Functional) | IMPLEMENTED | جدول `equipment_test_runs`، نوع البيانات SIMULATOR/REAL منفصل |
| واجهة RTL عربية | PARTIAL | مركز الاختبارات موصول بالخدمة (محاكي فقط)؛ بقية الشاشات حسب المواصفة |
| هجرات SQLite 001–008 مع نسخ احتياطي | IMPLEMENTED | |
| جداول telemetry (`plc_connection_sessions`, `plc_read_samples`) | MISSING | |
| تقارير/طباعة، RBAC كامل، استيراد FoxPro DBF | MISSING | |
| الخلاط | OutOfService | لا مسار تشغيل؛ تجاوز As-Built = SITE_VERIFICATION_REQUIRED |
