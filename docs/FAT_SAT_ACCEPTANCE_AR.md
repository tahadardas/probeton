# اختبارات واعتماد المصنع والموقع (FAT / SAT)

**هذا النموذج جزء من معايير تسليم النسخة النهائية ولا يشكل شهادة اعتماد حالية.**

| ID | الاختبار | المعيار | حالة البداية |
| --- | --- | --- | --- |
| F01 | بناء Windows Release نظيف | Build OK / WPF opens | NOT_RUN |
| F02 | SQLite migrations / foreign keys | Valid integrity_check / schema hashes | NOT_RUN |
| F03 | المحاكي 100 دورة | لا فقد بيانات ولا تجمد واجهة | NOT_RUN |
| F04 | حماية الكتابة | صفر أوامر PLC صادرة دون commissioning | NOT_RUN |
| F05 | استيراد نسخة DBF تجريبية | مطابقة أعداد/مبالغ/وصفات وتواريخ | NOT_RUN |
| F06 | Frame codec golden capture | bytes match verified original | BLOCKED_CAPTURE |
| F07 | Address mapping register+bit | مطابق CX-Programmer وCPU | BLOCKED_CXT |
| F08 | HMI port coexistence | لا تعارض master أو إشارة | BLOCKED_WIRING |
| F09 | Host Link 7E2 real read | read-only values stable | BLOCKED_SITE |
| F10 | Packet timeouts | لا Retry لأمر غير idempotent | BLOCKED_IMPLEMENTATION |
| F11 | فقد COM أثناء دفعة | Unknown until reconciled; no auto restart | BLOCKED_SITE |
| F12 | عودة الكهرباء | حالة PLC تُقرأ من جديد؛ لا أمر تشغيل تلقائي | BLOCKED_SITE |
| F13 | قراءة أوزان بمقاييس مختلفة | فرق ضمن حد معايرة موقعية | BLOCKED_LADDER |
| F14 | حدود الحماية/E-stop | الحمايات الصناعية لا تتجاوزها واجهة PC | BLOCKED_SITE |
| F15 | سجل Batch من بداية للنهاية | دعم ACK وsequence وتحقق إنتاج | BLOCKED_SITE |
| F16 | إيقاف خدمة/قاعدة/تطبيق أثناء الإنتاج | لا حركة غير متوقعة؛ استعادة صحيحة | BLOCKED_SITE |
| F17 | التحمل تحت الإشارات | التحديث لا يعيق HMI أو PLC | BLOCKED_SITE |
| F18 | مراجعة حقوق المستخدمين | viewer لا يرسل Command | BLOCKED_IMPLEMENTATION |
| F19 | طباعة وتقرير صبّة | مطابق سجل PLC والمواد | BLOCKED_IMPLEMENTATION |
| F20 | رجوع إلى النظام القديم | إجراء موثق متدرب عليه | BLOCKED_SITE |

## وثائق التوقيع

- CPU Model/Unit Version/Serial: __________________
- Project CXP/CXT Checksum (مأخوذ قراءة فقط): __________________
- Hardware Port, Cable, Adapter, PLC Setup: __________________
- Verified Golden Captures (checksum): __________________
- Engineer Name / Signature / Date: __________________
- Plant Supervisor Name / Signature / Date: __________________
- Rollback Path/Test: __________________
- Safety Review: __________________

لا تغيّر وضع PLC أو DIP Switch أو Ladder أو قيم الأوزان بالموقع أثناء اختبار تشخيصي دون فني مخوّل وخطة توقف آمنة.
