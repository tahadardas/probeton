# مصفوفة التحقق من الأوامر (04T)
كل الأوامر عبر `CommandRegistry` فقط. لا كتابة LIVE دون وحدة تحكم COMMISSIONED.

| الأمر | الحالة | التحقق |
|---|---|---|
| START_REQUEST (MSTART) | محاكي: مُثبت | ميدانيًا: FIELD_REQUIRED |
| RESET_NEXT_REQUEST (MURTRES) | محاكي: مُثبت | FIELD_REQUIRED |
| HOLD_REQUEST / HOLD_RELEASE (إيقاف مؤقت/استئناف) | غير مُثبت | NEEDS_ONSITE_VERIFICATION |
| Abort / Operational Stop | لا يوجد أمر مثبت في 04T | NOT_PROVEN — غير متاح |
| MIXER_* | محجوب | OutOfService |
| E-stop / تجاوز التشابكات | غير موجود عمدًا | — |
نتيجة المهلة: TimeoutUnknown بلا إعادة إرسال؛ يلزم قراءة ومطابقة.

## تحديث: التنفيذ الحي
الأوامر تُرسل فعليًا بعد اعتماد المهندس. START/RESET لهما تأكيد (MSTART/MURTSON). HOLD/RELEASE/MSURT بلا تأكيد مثبت: تُرسل مرة واحدة وتُسجَّل `SentUnverified` ويتحقق المهندس بصريًا.


## ملحق: تنزيل الوصفة لكل صبّة
انظر `docs/PI15004_COMMAND_INVENTORY_AR.md`. كلمات D16–D30 وD480–D502 تُكتب عبر RecipeDownloadPlan فقط مع قراءة تحقق؛ الوحدات غير متحققة ميدانيًا.
