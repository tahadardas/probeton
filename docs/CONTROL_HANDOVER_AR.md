# تسليم العمل بين المبرمج وفني OMRON

**ثوابت معروفة:** Windows-only، C# WPF SQLite، CPU CJ1M-CPU12؛ برنامج الكمبيوتر القديم FoxPro غالبًا؛ نموذج اتصال محفوظ COM6/19200/E/7/2/00؛ بروتوكول Host Link مرشح ولم يثبت.

**ملفات على المبرمج تسليمها للفني:** Capture protocol hypotheses, Candidate Tag Map, CXP variants list, Screenshot/photo of actual HMI and serial wiring (from owner), UI/PLC state machine, Open Questions sheet.

**ملفات على فني OMRON تسليمها للمبرمج (قراءة فقط إن أمكن):** ملف CXT/Readback/Program checksum للـCPU الحالي، IO Table، Symbol Table، Cross references للوصفات/أوامر بداية/انتظار/إعادة ضبط/انتهاء، PLC setup/communication settings، صور موصلات الكابلات والـDIP Switch قبل أي إجراء، وصف Interlocks وآليات السلامة، Capture Frame read-only مصادق عليه.

**قبل قبول أي كتابة:** لا يكفي نجاح قراءة DM؛ يطلب جدول لكل أمر ID/Source/Verified memory area/address/bit/state policy/edge-or-level/handshake/timeout/ack/readback/safety consequence/signatures. يجب فحص الأمر على منصة اختبار مستقلة أو في تشغيل تجريبي آمن مع مشرف مفوض، وتوفير Rollback. لا اختبار مباشر لأوامر E-Stop/Interlock bypass.

**توثيق زمن الاستجابة:** serial roundtrip observed vs UI response vs PLC scan, وتحليل bottleneck بدون تعديل Timers في Ladder لمجرد تسريع البرنامج.
