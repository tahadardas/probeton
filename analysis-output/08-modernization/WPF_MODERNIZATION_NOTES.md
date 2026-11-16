# ملاحظات إعادة البناء (تصميم فقط)
الكود القائم: `src/` (Domain/Infrastructure/Desktop)، 46 اختبار دخان، محاكاة فقط — انظر `docs/READ_FIRST_PROJECT_STATUS.md` و`docs/IMPLEMENTATION_BACKLOG.csv`.

مدخلات جديدة من هذا التحقيق يجب أن تنعكس لاحقًا (لم تُنفَّذ بعد في الكود):
1. إشارات الخلاط تُعرض مع **وسم المصدر**: حساس خام (`_42I/_43I`) مقابل مشتق (`IMX1ON/IMX1OF`)، والحالة الافتراضية `UNVERIFIED`.
2. حالة نظام ثابتة `MIXER_OUT_OF_SERVICE_UNVERIFIED` في نموذج الدفعة، وعدم وجود أي أمر باب/خلاط في الواجهة.
3. وسم `PLC_PROGRAM_VARIANT=UNKNOWN` وحقل إلزامي لـSHA/اسم المشروع المقارَن قبل أي وضع غير المحاكاة.
4. إضافة D585/D589/D590 كإشارات "غير مرجعية في Ladder" (مرشّحة فقط، READ_ONLY).
5. Golden tests للبروتوكول بعد توفر Trace.
