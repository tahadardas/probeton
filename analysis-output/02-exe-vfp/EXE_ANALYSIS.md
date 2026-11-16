# تحليل probeton.exe (Offline، على نسخة في /tmp، SHA مطابق للأصل)

SHA-256: `1e8410527ea0763430e156195aab02a8ecb16960768cafbf9b839f33247ec904` — 5,652,610 بايت.

| # | الحقيقة | الدليل (أداة/موضع) | الدرجة |
|---|---|---|---|
| E1 | PE32 x86 GUI، Machine 0x14C، Subsystem 2، EntryPoint 0x189E، ImageBase 0x400000، ختم زمني 1043145321 (2003-01-21) | pefile | VERIFIED_FILE |
| E2 | 4 أقسام فقط: `.text`(raw 0x400, 0xC00) `.rdata`(0x1000, 0x600) `.data`(0x1600, 0x200) `.rsrc`(0x1800, 0x4600). نهاية الأقسام = 0x5E00 | pefile | VERIFIED_FILE |
| E3 | Overlay = 5,628,546 بايت (99.57%) تبدأ عند 0x5E00. أول 766 بايت أيقونة ICO (32×32، 16 لون)، ثم رأس صغير ثم كتلة تبدأ عند **0x610C** بالبايتات `FE F2 EE 83 …`. إنتروبيا ≈ 7.997–7.999 على امتداد الملف كله | هذا التحليل (إزاحات 0x5E00..0x610C) | VERIFIED_FILE |
| E4 | الـstub هو stub مستقل لـVFP8: نصوص `VisualFoxProRuntime.8`، `DllOleInit`، `DllWinMain`، `regserver/unregserver`، `\Shell\Open\Command`، `gdiplus`، وManifest باسم `Microsoft.VisualFoxPro` + Common-Controls 6.0.0.0؛ ونص UTF-16 `VFP8R` عند 0x1C2C | FLOSS + pefile (`EXE_Strings_Evidence.csv`) | VERIFIED_FILE |
| E5 | الاستيراد: MSVCR70 (24)، KERNEL32 (LoadLibraryA، GetProcAddress، _lopen/_lread/_llseek، GetModuleFileNameA…)، USER32 (MessageBoxA، LoadStringA، wsprintfA)، ADVAPI32 (RegOpenKeyA…). لا استيراد لمنفذ تسلسلي/HASP مباشر | pefile | VERIFIED_FILE |
| E6 | لا توجد أي سلسلة مقروءة من منطق التطبيق في الـoverlay: بحث عن `SYSBIT`, `MSCOMM`, `OnComm`, `MURTBAS`, `COM6`, `HASP`, `PROBETON`, `.scx`, `recete`, `Mikser` (ASCII وUTF-16) → **صفر نتائج** سوى `VFP8R` في الـstub | بحث بايتات مباشر | VERIFIED_FILE |
| E7 | FoxLift 0.9.4: `inspect` → format=binary، magic_hits=0؛ `decompile` → exit 2، "no VFP modules found"؛ `extract` → exit 1، "no APP container header at derived base 0x610c (found fe f2 ee 83 …)" | `foxlift_inspect.json` | VERIFIED_FILE (أن الأداة تفشل) |
| E8 | استنتاج: الـoverlay مضغوط/مشفّر (بروتكتور)، لا حاوية APP قياسية؛ لا يمكن استعادة PRG/SCX من هذا الملف بالأدوات المتاحة | E3+E6+E7 | CORROBORATED (الاستنتاج) — آلية التشفير نفسها UNKNOWN |
| E9 | وجود `HASPFP32.DLL` في المجلد قرينة على حماية دونجل HASP، لكنه **غير مستورد** من الـstub ولا يظهر اسمه في الملف؛ العلاقة غير مثبتة | inventory + E5/E6 | HYPOTHESIS |
| E10 | `BIN/MSCOM/MSCOMM32.OCX` (103,744 B, sha c83ba650…) موجود؛ استخدام التطبيق له (أحداث OnComm، DCB…) **غير مثبت** بسبب E8 | inventory | HYPOTHESIS |

**ما لم يُنجَز (BLOCKED):** Ghidra/REA/GhidraMCP (غير مثبتة؛ ولا فائدة مرجوة بوجود overlay مشفّر)، تحليل ديناميكي (ممنوع على جهاز الإنتاج؛ يحتاج VM معزولة بلا منافذ + موافقة)، فك التشفير (ممنوع كسر حماية HASP/البروتكتور ضمن حدود المشروع).

**البدائل المتاحة لاستخراج المنطق:** DBF/FRX/INI + ملفات CXP/CXT + دليل المستخدم + HMI + (لاحقًا) Trace تسلسلي بإشراف مهندس الموقع + نص مصدر PRG لدى المطوّر الأصلي (Proksis/Pi Makina) إن وُجد.
