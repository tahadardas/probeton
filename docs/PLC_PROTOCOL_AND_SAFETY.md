# تصميم بوابة PLC والقيود الآمنة

## Controller profile

- `model = CJ1M-CPU12`, CPU firmware/unit version: UNKNOWN حتى المراجعة.
- `legacy serial candidate = COM6, 19200, Even, 7 data bits, 2 stop bits, station 00`.
- العنوان `COM6` خاص بجهاز الحاسوب القديم وليس ثابتًا للمحطة الجديدة.
- بروتوكول `OmronHostLink` فرضية عالية الاحتمال، لكن **غير معتمد** حتى تحليل Frame حقيقي وصورة منفذ وإعداد PLC Setup.
- الـCPU عادة يتيح RS-232C وPeripheral؛ اختيار المنفذ والـDIP/Mode لا يتم من التخمين.

## بنية التنفيذ المستقبلية

```text
WPF Views (UI thread)
   -> MVVM CommandHandler (non-blocking)
   -> Application Services / Batch Coordinator
   -> Single Owner PLC Agent (dedicated hosted service)
       -> bounded priority request queue (no concurrent serial requests)
       -> Tag registry + verification / policy
       -> Transport (SerialPort) + frame assembler
       -> Protocol codec (Host Link once proven)
       -> Read-back reconciliation + PLC-reported state
       -> timestamp + diagnostics
   -> PLC CJ1M-CPU12 (existing Ladder unchanged)
```

### العقد المطلوب

```csharp
public interface IPlcTransport { Task ConnectAsync(CancellationToken ct); Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken ct); Task DisconnectAsync(); }
public interface IPlcProtocol { ParsedFrame Parse(ReadOnlySpan<byte> frame); byte[] BuildVerifiedRead(PlcTag tag); }
public interface IPlcTagService { Task<TelemetryResult> ReadVerifiedAsync(string tagId, CancellationToken ct); }
public interface IPlcCommandCoordinator { Task<CommandReceipt> RequestApprovedAsync(OperatorIdentity actor, string commandId, string idempotencyKey, CancellationToken ct); }
```

`IPlcCommandCoordinator` لا يُفعّل في Production حتى تتوفر شروط الاعتماد، وخدمة التحكم لا ترسل أمرًا مبنيًا على `WRITE=T` وحده.

## حالات عدم اليقين

- Timeout بعد طلب كتابة لا يعني عدم تنفيذ الأمر؛ لا ترسل Retry أعمى.
- فقد الاتصال أثناء الإنتاج: الحالة `UnknownUntilReconciled` حتى التحقق من PLC وحالة الصبّة.
- إذا أصبحت قاعدة البيانات غير قابلة للكتابة، لا تُسجل صبّة حقيقية باعتبارها مكتملة دون سجل مؤكد ومصالحة لاحقة.
- محاولة فتح منفذ مشغول أو استخدام منفذي Master متزامنين ممنوعة.
- وسائل الـHMI/الدوائر المادية للإيقاف والحمايات لا تُستبدل بواجهة WPF ولا تعتمد على التطبيق.

## سياسة الانبعاثات إلى PLC

1. Fail closed: يبدأ دائمًا في Simulator حتى يختار مشرف مؤهل وضع قراءة فقط بعد توثيق Hardware.
2. Production write لا تفعل بخيار UI أو ملف JSON عادي؛ تحتاج إجراء commissioning بتوقيع ومراجعة خارجية وضوابط على الجهاز.
3. قائمة أوامر Allowlist لكل Controller Profile مع Evidence (Ladder cross-reference + capture + test signature + engineer approval).
4. كل تعديل لوصفة تُرسل لاحقًا له Version/Hash، واعتماد مشرف، وشروط حالة PLC.
5. لا تسمح بإعادة تنفيذ أمر تشغيل بعد Timeout إلا عند إثبات الحالة من PLC، مع إجراءات محددة للفني.
6. عزل Windows-HMI عن دوائر E-stop والحماية والكشف عن ضغط الهواء وحدود الوزن والموتورات.
7. تقييد الاستعلامات للحفاظ على اتصال مستقر: أولويات وأحمال قياس فعلية وميزانية إطارات؛ لا تجعل سرعة التحديث على UI تتسبب في تغيير مدة دورة PLC.

## اختبارات إلزامية

- التحقق من Serial pinout والتأريض والعزل وعدم تغيير DIP Switch دون مستند Commissioning.
- CRC/FCS frame validation، استجابة End Code، التقطيع بين Read/Write، إعادة وصل، فقد بايتات، فشل النقل.
- Golden Captures: قارن كل إطار Original/New byte-for-byte عند نفس الحالة.
- Data Quality: سنسور وزن، Unit, BCD, word order, bit polarity, zero/tare, range, stale.
- No Duplicate Batch, no unexpected restart, invalid recipe rejection, stale interlock reject.
- FAT بمحاكي ثم SAT بالموقع وفني مسؤول، وخطة رجوع فورية.

## مراجع رسمية

- OMRON CJ1M CPU datasheet: https://files.omron.eu/downloads/latest/datasheet/en/cj1m-cpu1_cpu_units_datasheet_en.pdf
- OMRON CJ1M operation manual: https://assets.omron.eu/downloads/latest/manual/en/w393_cj1m_g_h_cpu_units_operation_manual_en.pdf
- OMRON Host Link examples: https://automation-knowledge-base.omron.eu/support/solutions/articles/103000351547-sample-programs-for-host-link-commands
- OMRON CXP/CXT explanation: https://automation-knowledge-base.omron.eu/support/solutions/articles/103000351825-what-is-the-difference-between-files-with-the-extension-cxt-and-cxp-that-can-be-converted-using-the

لا تستخدم رموز Host Link القياسية كدليل على ما يرسله Probeton القديم بالفعل.
