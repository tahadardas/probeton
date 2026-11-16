# DBF/FPT — ملاحظات (قراءة فقط عبر dbfread على الأصل، دون كتابة)
- 135 جدول DBF، 6 FPT، 18 CDX، 328 FRX/338 FRT. المخطط الكامل: `artifacts/legacy-analysis/03_DB_SCHEMA.csv` (يُنسخ هنا كـ`DB_SCHEMA.csv`). خريطة الإشارات: `artifacts/plc-analysis/04_TAGS_vs_CXT.csv` (= `PLC_TAGS_DB_MAP`).
- FILES مقابل FILES1: 54 متطابق، 30 مختلف (`01-inventory/FILES_vs_FILES1.csv`)؛ تفاصيل الحقول: `FILES_FILES1_FIELD_DIFF.csv` (مثال PARECORD: 58 قيمة DEGER مختلفة — معاملات تشغيل مثل 110–117 = 9000/9000/1500/900/20/1000/3000/500 في FILES مقابل 2400/2400/600/400/60/200/500/200 في FILES1؛ المعنى UNKNOWN).
- SYSBIT: حقل AKTIF لصفوف `M TO PLC` (MURTBAS، MURTBEK، MMIXRES، MMIXSTR، MMIXSTP…) فارغ بايتيًا (ليس F).
- لا اختبار round-trip كتابة نُفِّذ (ممنوع على الأصل).
