# 00 — جاهزية الأدوات والفجوات (2026-11-07)

بيئة التنفيذ: صندوق Linux معزول (ليس حاسوب المجبل). لم يُشغَّل `probeton.exe`، ولم يُفتح أي منفذ COM، ولم يُتصل بالـPLC. العمل على نسخ/قراءة فقط.

| الأداة | الحالة | الدليل / الملاحظة |
|---|---|---|
| Python 3.10 + pyserial/openpyxl | متاح | لم يُفتح أي منفذ تسلسلي |
| pefile 2024.8.26 | **نُفّذ** | تحليل PE في `02-exe-vfp/EXE_ANALYSIS.md` |
| dbfread 2.0.7 / dbf 0.99.11 | **نُفّذ** (dbfread للقراءة؛ dbf مثبّت ولم يُستخدم) | `03-dbf-data/` |
| capstone 5.0.9 | مثبّت، لم يلزم | الـstub صغير (0xBCA بايت) |
| FoxLift 0.9.4 (AGPL-3.0، PyPI) | **نُفّذ → فشل متوقع** | `inspect`: format=binary، magic_hits=0؛ `decompile`: exit 2 "no VFP modules found"؛ `extract`: exit 1 — `02-exe-vfp/foxlift_inspect.json`. لا مصدر PRG مُستعاد |
| FLOSS 3.2.0 | **نُفّذ (static فقط)** | سلاسل الـstub سليمة؛ ما بعد 0x5E00 ضجيج عشوائي (لا أسماء FoxPro) |
| capa | **لم يُنفَّذ — BLOCKED/غير ضروري** | يستهدف قدرات PE؛ الـstub لا يحوي منطق الأعمال |
| Ghidra / GhidraMCP / REA | **BLOCKED** | غير مثبّتة هنا (تحتاج JDK مناسب + تنزيل + مراجعة ترخيص/أمان). لا قيمة متوقعة: الشيفرة الحقيقية داخل overlay مشفّر |
| Detect-It-Easy | **BLOCKED** | لم يُثبَّت؛ استُعيض عنه بإنتروبيا/بنية PE يدويًا |
| Cx-Proggrammer-MCP | **لم يُستخدم** | CX-Programmer نفسه صدّر CXT نصيًا (أدق)؛ أُعيد استخدام `tools/cxt_*.py` الخاصة بنا |
| SerialSnooper / أي التقاط | **لم يُنفَّذ** | لا Trace محفوظ؛ ممنوع على الخط الحي |
| RsaCtfTool | مستبعد | حسب القائمة |

## حادثة سلامة الأدلة (INTEGRITY-01)
مقارنة SHA-256 الحالية مع جرد سابق (artifacts/legacy-analysis/00_SOURCE_INVENTORY.csv) أظهرت تغيّر **3 ملفات أصلية فقط** في `Probeton/UTIL/DFOLDS/PLC/`:
`PI150-01T.cxp` (55717→55769 بايت)، `PI150-01T.bak` (55736→55717)، `PI150-01T.opt` (15159→14682).
التفسير الأرجح (HYPOTHESIS، متسق مع التواريخ): فتح CX-Programmer للملف وحفظه تلقائيًا؛ الـ`.bak` الحالي = نسخة `.cxp` الأصلية السابقة (SHA 774bffe6…)، وضاع `.bak` التاريخي (7f96e5a5…). **لم أعدّل أي ملف أصلي.** تصدير CXT للنسخة 01T جرى 16:13:35 UTC، قبل إعادة الحفظ 16:25:52. التوصية: استعادة الملفات الثلاثة من الـZIP الأصلي ووضع المجلد للقراءة فقط.

## الفجوات المتبقية
انظر `09-evidence/HIGH_RISK_UNKNOWNS.md` و`EXECUTIVE_FORENSIC_REPORT_AR.md` (قسم BLOCKERS).
