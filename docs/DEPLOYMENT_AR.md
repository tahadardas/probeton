# دليل Windows للتثبيت والتجهيز

## الحد الأدنى

- Windows 10/11 بإصدار مدعوم رسميًا لإطار .NET 10، جهاز تشغيل محلي بصلاحيات حاسوب مناسبة، وتثبيت .NET 10 SDK للبناء فقط.
- للتطبيق المنشور `--self-contained`: لا يحتاج تثبيت Runtime منفصل للمستخدم، لكن يخضع لتوافق Windows ومكتبات C++/drivers إذا أُضيفت لاحقًا.
- اتصال PCI/USB Serial صحي مع كابل OMRON مناسب، لا يُستخدم حتى تُثبت Pinout وGrounding والعزل والحماية الكهربائية.
- يفضل UPS لكل من كمبيوتر التحكم وشبكة الاتصال؛ لا تُغيّر مصدر طاقة PLC أو E-Stop عند تحديث البرنامج.

## معايير تجهيز الجهاز

1. تثبيت Windows Updates وUSB Serial Driver من مصدر موثوق، تعطيل Remote Assistance غير المطلوبة وAuto USB driver updates غير المختبرة أثناء التشغيل.
2. إعداد مستخدم Windows مشغّل محدود، مع منع الوصول إلى إعدادات تعريفات COM، وضبط شاشة توقف/قفل وفق السياسة العملية.
3. نظام Windows Firewall افتراضي: لا حاجة لأي منفذ وارد لأن التطبيق Local Only. لا تعرض Serial port عبر الإنترنت.
4. تثبيت البرنامج في `C:\Program Files\Propeton Next` وإعداد البيانات بموضع مناسب مع ACL. لا نسخ SQLite مباشرة وقت WAL من ملف مفتوح؛ استخدم SQLite Online Backup API.
5. تنفيذ اختبار SQLite integrity وامتحان استعادة نسخة إلى مكان منفصل.
6. في وضع Simulator، لا توصل كابل PLC مطلقًا لأغراض عرض المظهر فقط.
7. عند مرحلة ReadOnly لاحقة: سجل COM port الحالي ومعرف USB VID/PID وسلسلة المحوّل وParity/StopBits/Station بالصور والفحوص، وتأكد من عدم تعارض HMI.
8. بعد FAT/SAT المعتمد، سجل برنامج Windows وCXP وConfig hashes واسم المهندس، واحتفظ بنسخة legacy قادرة على العودة فورًا وفق إجراءات الموقع.

## أوامر بناء

```powershell
.\scripts\Build-Windows.ps1
.\scripts\Publish-Windows.ps1
```

`installer/PropetonNext.iss` قالب Inno Setup اختياري يقرأ الملفات المنشورة. لا يشمل أي خدمة PLC حقيقية.
