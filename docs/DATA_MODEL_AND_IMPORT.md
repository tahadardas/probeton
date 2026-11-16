# قاعدة البيانات SQLite واستيراد FoxPro

`src/Propeton.Infrastructure/Database/schema.sql` يحتوي النواة الأولية لجداول متحكمات وإشارات وأوامر وعمليات إنتاج وأصول ووصفات ومحاسبة مواد ومستخدمين وتدقيق. `Microsoft.Data.Sqlite` يستخدم `PRAGMA foreign_keys = ON`, `journal_mode=WAL`, `busy_timeout=5000`.

## التصميم

- لا تستخدم `FLOAT` لكميات إنتاج أو نقود؛ استخدم `INTEGER` بأصغر وحدة ثابتة مثل `quantity_m3_milli` أو `target_grams` و`basis_points`، وConvert في طبقة العرض فقط.
- تمييز `SIMULATOR` صراحة عبر `is_demo`, وعدم دمج سجلات المحاكاة مع تقارير الإنتاج الحقيقي.
- المستند التاريخي الأصلي Immutable مع Source row/hash، ومعاملة SQLite للتسجيل لا تفصل batch عن قياساته ومخزونه بلا سبب.
- WAL مناسب لعقدة Windows واحدة، ليس مناسبة لمشاركة ملف DB مباشرة عبر SMB أو أجهزة متعددة؛ إذا زاد عدد الحواسيب تستخدم خادم API في مرحلة لاحقة بدلاً من فتح ملف SQLite عبر الشبكة.
- جلسة كتابة واحدة قاعدة عمل تشغيلية، Read-only للاستعلامات، مؤشرات جداول وفق `EXPLAIN QUERY PLAN`.
- إعداد `busy_timeout` ليس حلًا مطلقًا للتنافس؛ اعتمد bounded writer queue ومراجعة زمن المعاملات والعمليات.

## مصادر FoxPro

- `FILES/RECIST.DBF`: وصفات.
- `FILES/PROD.DBF`, `FILES/curprod.dbf`: سجلات إنتاج قديمة؛ افحص Grain والوحدات والتواريخ.
- `FILES/SEVK.DBF`, `FILES/SEVKRAP.DBF`, `FILES/sevkizle.dbf`: شحن وتوريد.
- `FILES/MANUEL.DBF`: سجل إنتاج يدوي.
- `FILES/NEM.DBF`: رطوبة.
- `FILES/TESIS.DBF`: مواقع أو تعريفات المجبل.
- `FILES/USRIGHT.DBF`: مصفوفة صلاحيات قديمة، لا تنقل كلمات المرور إن وجدت.
- `FILES/SYSBIT.DBF`, `FILES/SYSREG.DBF`, `FILES/PARECORD.DBF`: خرائط هامة ولكن غير معتمدة للكتابة.
- `.FPT` memo و`.CDX` فهارس تحتاج أدوات DBF واعية للترميز والمنطق؛ لا تعتمد نصوص `.DBF` وحدها لاستكمال البيانات.

### إجراء الترحيل

1. اقرأ جدول الجداول والحقول ونوع DBF ومقارنة `FILES` vs `FILES1`.
2. انسخ نسخة Snapshot من DBF/FPT/CDX؛ لا تستورد من ملفات يستخدمها البرنامج القديم مباشرة.
3. حدد ترميزات Windows-1256/1254/OEM تاريخيًا من حقول ممثلة قبل فك النص؛ لا تستخدم replace مع فقدان صامت.
4. اصنع Stage Tables أو JSONL مع hash ومؤشرات سجل المصدر والمحاذاة.
5. استورد Customers/Jobsites/Materials/Recipes/Orders/Dispatch/Production/Audits حسب مفاتيح وقيم المصدر؛ لا تولد Customer Names من التخمين.
6. تحقق من عدد الصفوف والأرصدة والوحدات والتواريخ وترقيم الصبات واختلاف الأعوام بين المصدر والمقصد، وسجّل الاستثناءات.
7. اعتمد dry-run مع تقرير ملون ثم Import idempotent وRollback على الجداول الجديدة، وأبْق نسخة FoxPro الأصلية ReadOnly.

## صلاحيات

جدول المستخدمين في schema لا يحتوي مستخدمًا افتراضيًا ولا أي كلمة مرور. يجب على المبرمج تنفيذ First-Run Wizard لإنشاء مسؤول محلي بكلمة مرور Argon2id/PBKDF2 بإعدادات سليمة وتسجيل تغيير/دخول/خروج. لا يسمح بتخطي شاشة الاعتماد عند تفعيل عمليات فعلية، ويجب حماية قاعدة SQLite وملفات النسخ بنظام Windows ACL وقرص مشفر قدر الإمكان.
