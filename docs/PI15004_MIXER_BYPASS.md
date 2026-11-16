# PI150-04T — الخلاط وإشارات bypass (As-Built غير مثبت)

المهندس السابق عطّل الخلاط **ولا يعرف أحد حتى الآن أين**. هذا الملف يوثّق ما يقوله Ladder 04T فقط. موضع التعديل الفعلي (PLC حي / أسلاك / Probeton) = `SITE_VERIFICATION_REQUIRED`.

## ما يفعله Ladder 04T لتغذية الخلاط الراجعة (HIGH)

- `IMX1ON` (65.13) = `OUT` من `_42I` (CIO 2.09) — «غطاء الخلاط مفتوح» (MAIN#87).
- `IMX1OF` (65.14) = `OUT` من `_43I` (CIO 2.10) — «غطاء الخلاط مغلق» (MAIN#88).
- `IMX2OF` (66.00) = `OUT` من `P_On` أي **دائمًا TRUE** (MAIN#239): الخلاط 2 «مغلق» افتراضيًا.
- `MMIX1RES` (25.10) نبضة DIFU من: `(_490M AND _493M) OR (IMX1OF AND IMX2OF AND _501M)` (MAIN#576)، وتُضبط SET أيضًا عند إعادة ضبط الإسمنت (MAIN#44).
- `MURTBIT` (59.04) تُضبط فقط عند `_494M AND MMIX1RES` (MAIN#582).

## الأثر العملي

1. `MURTSON` (نهاية الإنتاج) **لا تعتمد** على الخلاط (MAIN#545).
2. `MURTBIT` (اكتمال الدفعة) تعتمد على `MMIX1RES`: إما مسار `_490M/_493M` الداخلي أو **حساس غطاء الخلاط المغلق الحقيقي `_43I` (CIO 2.10)** مع `_501M`.
3. على مجبل بلا خلاط عامل، إن لم يكن `_43I` TRUE (مثلًا بسلك جسر/تجاوز) ولا يتحقق المسار الداخلي، قد لا تظهر `MURTBIT` وقد تتوقف دورة التفريغ التالية. **هذا ما يجب إثباته ميدانيًا قبل اعتبار أي مجبل جاهزًا.**
4. 01T/02T/03T تحاكي `IMX1ON/IMX1OF` داخليًا (البِتّات 156.03/156.06 مع مؤقتات T0050/T0051) بينما 04T لا تفعل — لذا يجب معرفة أي مشروع محمّل فعلًا.

## اختبار القراءة الميدانية المقترح (لا كتابة)

من CX-Programmer (Online، مراقبة فقط) أو بقراءة Host Link عبر هذا البرنامج بعد اعتماد الاتصال: راقب `_42I` (2.09) و`_43I` (2.10) و`IMX1ON/IMX1OF/IMX2OF` و`MMIX1RES` و`_494M` و`MURTSON/MURTBIT` أثناء صبّة. النتيجة تحسم الفرضيات (A) محاكاة داخل PLC حي، (B) تجاوز كهربائي/ميكانيكي، (C) تعديل خارج PLC.

## جدول الرموز ذات الصلة

| الرمز | العنوان | يكتبه | يقرأه |
|---|---|---|---|
| _42I | 2.09 | — | MAIN#87; MAIN#31; MAIN#465 |
| _43I | 2.10 | — | MAIN#88; MAIN#31; MAIN#465 |
| MMIXENB | 24.00 | MAIN#494; MAIN#45 | MAIN#89; MAIN#549; MAIN#550; MAIN#551 …+1 |
| MMIX1AC | 24.01 | MAIN#561; MAIN#563; MAIN#566; MAIN#567 …+1 | MAIN#562; MAIN#567; MAIN#741 |
| MMIX1CL | 24.03 | MAIN#573; MAIN#574; MAIN#45 | MAIN#574; MAIN#742 |
| _490M | 24.09 | MAIN#567; MAIN#45 | MAIN#568; MAIN#576 |
| _493M | 24.12 | MAIN#574; MAIN#45 | MAIN#576 |
| _501M | 25.04 | MAIN#45; MAIN#575; MAIN#575 | MAIN#576; MAIN#576 |
| MMIX1RES | 25.10 | MAIN#44; MAIN#576 | MAIN#45; MAIN#582 |
| MX1KAP | 59.08 | MAIN#577; MAIN#579 | MAIN#578 |
| MX2KAP | 59.09 | MAIN#775; MAIN#778 | MAIN#778 |
| TR_MIX | 60.10 | — | — |
| GAGR1MX | 61.01 | MAIN#608 | MAIN#231; MAIN#613; MAIN#704 |
| GAGR2MX | 61.02 | MAIN#609 | — |
| GCMMX | 61.03 | MAIN#610 | MAIN#231; MAIN#613; MAIN#733; MAIN#734 …+2 |
| GSUMX | 61.04 | MAIN#611 | MAIN#231; MAIN#613; MAIN#731 |
| GKTMX | 61.05 | MAIN#612 | MAIN#231; MAIN#613; MAIN#728; MAIN#729 |
| GCM2MX | 63.04 | — | — |
| IMX1ON | 65.13 | MAIN#87 | MAIN#221; MAIN#567; MAIN#575; MAIN#741 |
| IMX1OF | 65.14 | MAIN#88 | MAIN#225; MAIN#494; MAIN#574; MAIN#576 …+3 |
| IMX2ON | 65.15 | MAIN#240 | MAIN#575 |
| IMX2OF | 66.00 | MAIN#239 | MAIN#576 |
| IMX2UCGN | 66.01 | — | — |
| IMXDOLU | 66.03 | MAIN#89 | MAIN#494 |
| IMXUCGN | 66.04 | MAIN#72 | MAIN#514; MAIN#525; MAIN#532; MAIN#584 …+5 |
| IMX1SEC | 66.05 | MAIN#99 | MAIN#561; MAIN#566; MAIN#573; MAIN#742 |
| IMX2SEC | 66.06 | MAIN#240 | — |
| IMX22ON | 66.14 | — | — |
| IMX22OF | 66.15 | — | — |
| IKV1MIX | 67.02 | — | — |
| IKV2MIX | 67.05 | — | — |
| IMX2KOVA | 67.12 | — | — |
| IMX2TRMX | 67.13 | — | — |
| IMX2DOLU | 68.10 | — | — |
| IMXOTO | 68.14 | — | — |
| IMXKPAC | 70.10 | MAIN#222 | MAIN#221; MAIN#221; MAIN#741 |
| IMXKPKP | 70.11 | MAIN#226 | MAIN#225; MAIN#225; MAIN#742 |
| QMX1AC | 74.04 | MAIN#741 | MAIN#223; MAIN#743 |
| QMX1KP | 74.05 | MAIN#742 | MAIN#227; MAIN#743 |
| QMX2AC | 74.06 | — | — |
| QMX2KP | 74.07 | — | — |
| QMXPLOT | 75.00 | — | — |
| QMX2STP | 75.08 | — | — |
| QMX1STP | 75.09 | — | — |
| MIXERON | 86.03 | — | — |
| MIXEROFF | 86.06 | — | — |
| MMIXKRST | 88.00 | MAIN#45; MAIN#542; MAIN#553 | MAIN#550 |
| Test_MXACSR | 99.00 | — | — |
| Test_MXCLSR | 99.01 | — | — |
| Test_MX1ON | 99.02 | — | — |
| Test_MX1OF | 99.03 | — | — |
| MMIX2ENB | 121.00 | — | — |
| MMIX2AC | 121.01 | — | — |
| MMIX2CL | 121.02 | — | — |
| MMIX2RES | 122.04 | — | — |
| MMIX22AC | 122.09 | — | — |
| MMIX22CL | 122.10 | — | — |
| MMIX1STR | 123.04 | MAIN#44 | — |
| MMIX1STP | 123.05 | MAIN#44 | — |
| MMIX2STR | 123.08 | MAIN#44 | — |
| MMIX2STP | 123.09 | MAIN#44 | — |
| MIXER | 216.03 | MAIN#41 | MAIN#32 |
| MMIXRESB | 224.08 | — | — |
| MX1GSURE | D60 | MAIN#591; MAIN#606 | MAIN#606; MAIN#591; MAIN#770 |
| MX1TSURE | D61 | — | MAIN#606 |
| MXKSURE | D63 | MAIN#552 | — |
| MX1MKUP | D108 | MAIN#28 | MAIN#581 |
| MX2MKUP | D110 | MAIN#28 | — |
| MX2GSURE | D155 | — | — |
| MX2TSURE | D156 | — | — |
| MX2KSURE | D158 | — | — |
| MXPER | D165 | MAIN#47; MAIN#466; MAIN#544 | MAIN#544; MAIN#494; MAIN#494; MAIN#494 …+2 |
| MX2PER | D174 | MAIN#671; MAIN#672 | — |
| MXKRSR | D208 | MAIN#326 | MAIN#597 |
| MXBOSR | D209 | MAIN#326 | MAIN#597 |
| MXACSR | D210 | MAIN#326 | MAIN#597 |
| MXBEKSR | D211 | MAIN#326 | MAIN#597 |
| MXSTR | D274 | — | MAIN#604 |
| MXSTP | D275 | — | MAIN#604 |
| MXOFSR | D464 | — | — |
| MXONSR | D465 | — | — |
| MXBOSSR | D467 | — | — |
| SMXKRSR | D489 | MAIN#47; PANEL_MOD#30 | MAIN#326 |
| SMXBOSR | D490 | MAIN#47; PANEL_MOD#30 | MAIN#326 |
| SMXACSR | D491 | MAIN#47; PANEL_MOD#30 | MAIN#326 |
| SMXBKSR | D492 | MAIN#47; PANEL_MOD#30 | MAIN#326 |
| MMIXRES | D585 | MAIN#47 | — |
| MMIXSTR | D589 | — | — |
| MMIXSTP | D590 | — | — |
| MIXPER | D790 | MAIN#47 | — |
| MXKSRCP | D1288 | MAIN#551 | MAIN#552 |
| MX2KSRCP | D1292 | — | — |
| MIXKAP | D2033 | — | PANEL_MOD#6; PANEL_MOD#7 |
