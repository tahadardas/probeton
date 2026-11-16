> **تحديث مراجعة 2026-11-07:** أُضيف مركز فحص المعدات Offline المكوّن من 16 مجموعة، مع مرجع تاريخي منتقى من `PI150-04T` (44 إشارة)، وتسجيل اختبارات الملفات في SQLite وهجرة 007. **لا اتصال حقيقي ولا تحكم بالمعدات.** ابدأ بـ`docs/PROPETON_NEXT_FULL_AUDIT_AR.md` ثم `docs/CLAUDE_CODE_CONTINUATION_PROMPT_AR.md`.

# Propeton Next — Windows Industrial Desktop

هذا المستودع **نقطة انطلاق فعلية قابلة للبناء على Windows** باستخدام **C# / .NET 10 / WPF / SQLite**، ويتضمن واجهة محاكاة، SQLite، بوابة نماذج PLC، واختبارات أولية، إلى جانب برومبت تنفيذ كامل لتحليل البرنامج القديم الموجود في المجلد `propeton` وإكمال وظائفه.

> **الحالة الحالية: Foundation / Simulator فقط.** لا يتحكم هذا الإصدار بالمجبل الحقيقي، ولا يفتح COM تلقائيًا، ولا يرسل أوامر تشغيل للـPLC. لا تمثل واجهة المحاكاة أو القيم الافتراضية صبّة حقيقية. يجب عدم استخدامه في الإنتاج قبل استكمال التطوير والتحقق الميداني.

## قرار التقنيات

| طبقة | تقنية |
| --- | --- |
| واجهة Windows | WPF / XAML، C#، RTL، أرقام إنجليزية |
| التنفيذ | .NET 10، مهام غير متزامنة، MVVM في النسخة النهائية |
| قاعدة محلية | SQLite بواسطة Microsoft.Data.Sqlite، WAL، Foreign Keys، معاملات |
| PLC | OMRON CJ1M-CPU12، منفذ Serial يحدد بعد التحقق |
| فرضية اتصال | Host Link في وضعية قراءة فقط بعد إثباتها؛ ليست حقيقة نهائية |
| مرحلة الانطلاق | Offline Simulator + Legacy Audit |

## طريقة ترتيب المجلدات على جهاز Windows

```text
D:\PlantControl\
  propeton\                     <-- المجلد القديم بالاسم الذي طلبته، دون تعديل
  Propeton_Next_Windows\        <-- فك ضغط حزمة المشروع الجديد
    Propeton.Next.slnx
    README_AR.md
    MASTER_IMPLEMENTATION_PROMPT_AR.md
    src\
    tests\
    scripts\
    docs\
    legacy-reference\
```

يتعامل المحلل مع الاسم `propeton` كما هو؛ وإذا كان المشروع داخل `propeton\Probeton` يستكشف الجذر الفعلي تلقائيًا. لا تنقل/تستبدل ملفات EXE وDBF وCXP الأصلية.

## تشغيل نسخة المعاينة على Windows

1. ثبّت **.NET 10 SDK** وأدوات Visual Studio لدعم WPF وDesktop development. الاستعادة الأولى لحزم NuGet قد تتطلب الإنترنت.
2. افتح `Propeton.Next.slnx` في Visual Studio حديث يدعم .NET 10، أو استخدم Terminal.
3. شغّل `powershell -ExecutionPolicy Bypass -File .\scripts\Build-Windows.ps1`.
4. شغّل `scripts\Run-Propeton.bat`، أو `dotnet run --project .\src\Propeton.Desktop`.
5. في الواجهة، استخدم «بدء صبة افتراضية»؛ تُحفظ السجلات محليًا في `%LOCALAPPDATA%\PropetonNext\propeton.sqlite`.
6. للنشر: `powershell -File .\scripts\Publish-Windows.ps1`، ثم افحص `artifacts\win-x64`.

## تدقيق المشروع القديم

```powershell
python .\tools\legacy_audit.py ..\propeton --out .\artifacts\legacy-analysis
```

يمكن أيضًا تمرير مسار أي مجلد أو مسار `Probeton.zip` إلى أداة التدقيق؛ تحلل أسماء الملفات وترويسات DBF فقط، دون تنفيذ EXE أو قراءة سجلات العملاء. يجب استخدام CX-Programmer وNS-Designer على Windows لاستخراج المحتوى من CXP/IPP.

## البدء لدى المبرمج

اقرأ `MASTER_IMPLEMENTATION_PROMPT_AR.md` أولًا، ثم:
- `docs/LEGACY_EVIDENCE.md` + `legacy-reference/Probeton_Legacy_PLC_TagMap.json`.
- `docs/PLC_PROTOCOL_AND_SAFETY.md`.
- `docs/PRODUCT_AND_UI_SPEC_AR.md`.
- `docs/DATA_MODEL_AND_IMPORT.md`.
- `docs/IMPLEMENTATION_BACKLOG.csv`.
- `docs/FAT_SAT_ACCEPTANCE_AR.md`.

## ما تم تنفيذه في هذه الحزمة وما لم يُنجز

**منفذ:** مشروع .NET، نافذة WPF RTL متعددة الأقسام، بيانات إنتاج افتراضية وتحديث واجهة، تخزين محلي للجلسات الافتراضية، SQL Schema مرجعي، بناء Windows، اختبار codec رياضي دون إرسال، Guard يمنع تنفيذ كتابة PLC.

**غير منفذ بعد:** الاتصال الفعلي بـCJ1M، الاستعلام عن Tags حقيقية، استنتاج حالة الخلط من الـLadder، وظائف التحكم بالمجبل، ترحيل سجلات DBF، منظومة حسابات مستخدمين قابلة للاستخدام، مطابقة صفحات التطبيق القديم، التقارير والطباعة، نسخ احتياطي مجدول، FAT/SAT. هذه المهام موجودة بشكل صريح في البرومبت والـBacklog؛ لا يجوز تقديمها للمشغل على أنها جاهزة.

لا يوجد وعد بتغيير زمن دورة Ladder أو رفع سرعة المحركات: الهدف هو أقصى استجابة لواجهة Windows دون المساس بحمايات PLC أو تحميل الاتصال التسلسلي بما يفوق قدرته.
