# PI150-04T — سجل الأوامر المرشحة (PC → PLC)

كل أمر هنا **غير معتمد للكتابة** (`NOT_APPROVED`). الدليل المتاح: Ladder (04T) + رموز SYSBIT القديمة. الدليل غير المتاح: Capture لما يرسله Probeton فعلًا، ونسخة PLC المحملة، واختبار ميداني. التحقق بـ`NEEDS_ONSITE_VERIFICATION`.

| CommandId | Tag | العنوان | النوع | Ladder يكتب | Ladder يقرأ | الدلالة (edge/level) | مصدر قديم | الحالة |
|---|---|---|---|---|---|---|---|---|
| START_REQUEST | MURTBAS | D576 | UINT | MAIN#20; MAIN#47 | MAIN#19; MAIN#20 | level (قيمة 1) — يصفّرها الـPLC عند إعادة الضبط (MAIN#47) وفي وضع اللوحة (MAIN#20) | SYSBIT#352 ADR=0541 OM=576/ | NEEDS_ONSITE_VERIFICATION |
| HOLD_REQUEST | MURTBEK | D577 | UINT | MAIN#47; MAIN#621; MAIN#622 | MAIN#592 | level (قيمة 1) — يصفّرها MBEKCOZ/الـPLC (MAIN#622, #47) | SYSBIT#353 ADR=0542 OM=577/ | NEEDS_ONSITE_VERIFICATION |
| RESET_NEXT_REQUEST | MURTRES | D578 | UINT | MAIN#47; PANEL_MOD#39 | MAIN#21 | level (قيمة 1) — يصفّرها الـPLC بعد T0046 (MAIN#47) | SYSBIT#354 ADR=0543 OM=578/ | NEEDS_ONSITE_VERIFICATION |
| HOLD_SET_REQUEST | MBEKLE | D582 | UINT | MAIN#47; MAIN#68; MAIN#621 | MAIN#620 | level — مقروء بـMAIN#620 | SYSBIT#358 ADR=0547 OM=582/ | NEEDS_ONSITE_VERIFICATION |
| HOLD_RELEASE_REQUEST | MBEKCOZ | D581 | UINT | MAIN#47; MAIN#622 | MAIN#593 | level — مقروء بـMAIN#593 | SYSBIT#357 ADR=0546 OM=581/ | NEEDS_ONSITE_VERIFICATION |
| NEXT_BATCH_ENABLE | MSURT | D605 | UINT | — | MAIN#22 | level — مقروء بـMAIN#22 (يغذّي MMSURT) | SYSBIT#381 ADR=055E OM=605/ | NEEDS_ONSITE_VERIFICATION |
| MIXER_START | MMIXSTR | D589 | UINT | — | — | خارج الخدمة — الخلاط معطّل | SYSBIT#365 ADR=054E OM=589/ | OUT_OF_SERVICE |
| MIXER_STOP | MMIXSTP | D590 | UINT | — | — | خارج الخدمة | SYSBIT#366 ADR=054F OM=590/ | OUT_OF_SERVICE |
| MIXER_RESET | MMIXRES | D585 | UINT | MAIN#47 | — | خارج الخدمة | SYSBIT#361 ADR=054A OM=585/ | OUT_OF_SERVICE |

**ملاحظة سلامة:** لا يوجد في Ladder 04T أي شرط يقرأ `MMIXSTR/MMIXSTP/MMIXRES` (لا مرجع سوى التصفير الجماعي في MAIN#47)، فلا أثر لها؛ تبقى `OUT_OF_SERVICE` ولا تُولَّد لها أي واجهة تشغيل.
التسلسل المقترح لاختبار التحقق الميداني (قراءة أولًا): راقب `MSTART/MPLCBAS/MURTSON/MURTBIT/MUPDATE` أثناء صبّة يشغّلها الـHMI، ثم Capture للإطارات التسلسلية من Probeton القديم (سلبي)، ثم فقط بعد توقيع المشرف تُعتمد كتابة `MURTBAS` على صبّة اختبارية بلا مواد.
