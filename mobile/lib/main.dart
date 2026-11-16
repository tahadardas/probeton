import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:mobile_scanner/mobile_scanner.dart';

void main() => runApp(const PropetonApp());

/// Address(es) and key of the plant PC. The key is kept in Android secure storage.
class Pairing {
  Pairing(this.urls, this.key);
  final List<String> urls;
  final String key;

  /// Pairing link shown as a QR code on the plant PC: propeton://pair?u=URL1,URL2&k=KEY
  static Pairing? parse(String text) {
    final uri = Uri.tryParse(text.trim());
    if (uri == null || uri.scheme != 'propeton' || uri.host != 'pair') return null;
    final u = uri.queryParameters['u'], k = uri.queryParameters['k'];
    if (u == null || k == null || k.length < 16) return null;
    final urls = u.split(',').map((e) => e.trim()).where((e) => e.startsWith('http://') || e.startsWith('https://')).toList();
    return urls.isEmpty ? null : Pairing(urls, k);
  }
}

const _store = FlutterSecureStorage();

Future<Pairing?> loadPairing() async {
  final u = await _store.read(key: 'urls'), k = await _store.read(key: 'key');
  if (u == null || k == null) return null;
  return Pairing(u.split(','), k);
}

Future<void> savePairing(Pairing p) async {
  await _store.write(key: 'urls', value: p.urls.join(','));
  await _store.write(key: 'key', value: p.key);
}

Future<void> clearPairing() async {
  await _store.delete(key: 'urls');
  await _store.delete(key: 'key');
}

/// Read-only client: GET only, tries each saved address until one answers.
class PlantClient {
  PlantClient(this.pairing);
  final Pairing pairing;
  String? _good;

  Future<Map<String, dynamic>> get(String path) async {
    final order = [if (_good != null) _good!, ...pairing.urls.where((u) => u != _good)];
    Object? last;
    for (final base in order) {
      try {
        final r = await http.get(Uri.parse('$base$path'), headers: {'Authorization': 'Bearer ${pairing.key}'}).timeout(const Duration(seconds: 4));
        if (r.statusCode == 401) throw const AuthException();
        if (r.statusCode != 200) throw Exception('HTTP ${r.statusCode}');
        _good = base;
        return jsonDecode(utf8.decode(r.bodyBytes)) as Map<String, dynamic>;
      } on AuthException {
        rethrow;
      } catch (e) {
        last = e;
      }
    }
    throw last ?? Exception('no address');
  }
}

class AuthException implements Exception {
  const AuthException();
}

class PropetonApp extends StatelessWidget {
  const PropetonApp({super.key});
  @override
  Widget build(BuildContext context) => MaterialApp(
        title: 'Propeton',
        debugShowCheckedModeBanner: false,
        theme: ThemeData(colorSchemeSeed: const Color(0xFF2F6FDB), brightness: Brightness.dark, useMaterial3: true),
        builder: (c, w) => Directionality(textDirection: TextDirection.rtl, child: w!),
        home: const Gate(),
      );
}

class Gate extends StatefulWidget {
  const Gate({super.key});
  @override
  State<Gate> createState() => _GateState();
}

class _GateState extends State<Gate> {
  Pairing? _p;
  bool _loaded = false;
  @override
  void initState() {
    super.initState();
    loadPairing().then((p) => setState(() { _p = p; _loaded = true; }));
  }

  @override
  Widget build(BuildContext context) {
    if (!_loaded) return const Scaffold(body: Center(child: CircularProgressIndicator()));
    if (_p == null) return PairScreen(onPaired: (p) async { await savePairing(p); setState(() => _p = p); });
    return Dashboard(pairing: _p!, onUnpair: () async { await clearPairing(); setState(() => _p = null); });
  }
}

class PairScreen extends StatefulWidget {
  const PairScreen({super.key, required this.onPaired});
  final Future<void> Function(Pairing) onPaired;
  @override
  State<PairScreen> createState() => _PairScreenState();
}

class _PairScreenState extends State<PairScreen> {
  String _msg = 'وجّه الكاميرا نحو رمز الربط في برنامج المعمل (الربط الخارجي)';
  bool _busy = false;
  final _text = TextEditingController();

  Future<void> _try(String raw) async {
    if (_busy) return;
    final p = Pairing.parse(raw);
    if (p == null) { setState(() => _msg = 'هذا ليس رمز ربط Propeton'); return; }
    setState(() { _busy = true; _msg = 'جارٍ الاتصال بالمعمل...'; });
    try {
      await PlantClient(p).get('/api/v1/status');
      await widget.onPaired(p);
    } on AuthException {
      setState(() => _msg = 'المفتاح مرفوض. جدّد الرمز من البرنامج وامسحه ثانية.');
    } catch (_) {
      setState(() => _msg = 'تعذّر الوصول للمعمل. تأكد أن الهاتف على نفس الشبكة وأن «السماح من الشبكة المحلية» مفعّل وأن الجدار الناري يسمح بالمنفذ.');
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('ربط مع المعمل')),
        body: Column(children: [
          Expanded(
            child: MobileScanner(onDetect: (cap) {
              for (final b in cap.barcodes) {
                final v = b.rawValue;
                if (v != null) { _try(v); break; }
              }
            }),
          ),
          Padding(padding: const EdgeInsets.all(14), child: Text(_msg, textAlign: TextAlign.center)),
          Padding(
            padding: const EdgeInsets.fromLTRB(14, 0, 14, 14),
            child: Row(children: [
              Expanded(child: TextField(controller: _text, decoration: const InputDecoration(hintText: 'أو الصق رابط الربط', border: OutlineInputBorder()), textDirection: TextDirection.ltr)),
              const SizedBox(width: 8),
              FilledButton(onPressed: () => _try(_text.text), child: const Text('ربط')),
            ]),
          ),
        ]),
      );
}


// ---------- helpers ----------
String two(int n) => n.toString().padLeft(2, '0');
DateTime? parseT(dynamic v) => v == null ? null : DateTime.tryParse('$v')?.toLocal();
String fmtDT(dynamic v) { final d = parseT(v); return d == null ? '-' : '${d.year}-${two(d.month)}-${two(d.day)} ${two(d.hour)}:${two(d.minute)}'; }
String fmtT(dynamic v) { final d = parseT(v); return d == null ? '-' : '${two(d.hour)}:${two(d.minute)}:${two(d.second)}'; }
String num1(dynamic v, [int d = 1]) => v == null ? '-' : (v as num).toStringAsFixed(d);
const groupAr = {'AGG': 'ركام', 'CEM': 'إسمنت', 'WAT': 'ماء', 'ADD': 'إضافة'};
String statusAr(String s) => s.startsWith('COMPLETE') ? 'مكتملة' : s.startsWith('ABORT') || s.startsWith('CANCEL') ? 'ملغاة' : s.startsWith('FAIL') ? 'فاشلة' : s.startsWith('RUN') || s.startsWith('LIVE') ? 'جارية' : s;
Color sevColor(String s) => s == 'Critical' ? Colors.redAccent : s == 'Warning' ? Colors.amber : Colors.lightBlueAccent;
Color devColor(num? p) { if (p == null) return Colors.grey; final a = p.abs(); return a > 5 ? Colors.redAccent : a > 2 ? Colors.amber : Colors.greenAccent; }

Widget kv(String a, String b, {Color? c}) => Padding(
      padding: const EdgeInsets.symmetric(vertical: 3),
      child: Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, crossAxisAlignment: CrossAxisAlignment.start, children: [
        Flexible(child: Text(a)), const SizedBox(width: 8), Flexible(child: Text(b, style: TextStyle(color: c, fontWeight: FontWeight.w600), textAlign: TextAlign.end)),
      ]),
    );

Widget card(String title, List<Widget> kids) => Card(
      margin: const EdgeInsets.fromLTRB(12, 6, 12, 6),
      child: Padding(padding: const EdgeInsets.all(14), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        if (title.isNotEmpty) Text(title, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.bold, color: Color(0xFF8FB7D8))),
        if (title.isNotEmpty) const SizedBox(height: 8), ...kids,
      ])),
    );

/// Loads one endpoint and rebuilds with the result (shared by the list screens).
class Loader<T> extends StatefulWidget {
  const Loader({super.key, required this.load, required this.builder, this.every});
  final Future<T> Function() load;
  final Widget Function(BuildContext, T) builder;
  final Duration? every;
  @override
  State<Loader<T>> createState() => _LoaderState<T>();
}

class _LoaderState<T> extends State<Loader<T>> {
  T? _v;
  String? _err;
  Timer? _t;
  bool _busy = false;
  @override
  void initState() {
    super.initState();
    _go();
    if (widget.every != null) _t = Timer.periodic(widget.every!, (_) => _go());
  }

  @override
  void didUpdateWidget(covariant Loader<T> old) { super.didUpdateWidget(old); _go(); }
  @override
  void dispose() { _t?.cancel(); super.dispose(); }

  Future<void> _go() async {
    if (_busy) return;
    _busy = true;
    try {
      final v = await widget.load();
      if (mounted) setState(() { _v = v; _err = null; });
    } on AuthException {
      if (mounted) setState(() => _err = 'المفتاح لم يعد صالحاً. افصل الربط وامسح الرمز من جديد.');
    } catch (_) {
      if (mounted) setState(() => _err = 'لا اتصال بالمعمل. تحقق من الشبكة.');
    } finally { _busy = false; }
  }

  @override
  Widget build(BuildContext context) {
    final err = _err;
    return RefreshIndicator(
      onRefresh: _go,
      child: _v == null
          ? ListView(children: [Padding(padding: const EdgeInsets.all(40), child: Center(child: err == null ? const CircularProgressIndicator() : Text(err, textAlign: TextAlign.center)))])
          : Column(children: [
              if (err != null) Container(width: double.infinity, margin: const EdgeInsets.all(8), padding: const EdgeInsets.all(10), decoration: BoxDecoration(color: const Color(0x33FF5252), borderRadius: BorderRadius.circular(10)), child: Text(err)),
              Expanded(child: widget.builder(context, _v as T)),
            ]),
    );
  }
}

// ---------- shell with tabs ----------
class Dashboard extends StatefulWidget {
  const Dashboard({super.key, required this.pairing, required this.onUnpair});
  final Pairing pairing;
  final Future<void> Function() onUnpair;
  @override
  State<Dashboard> createState() => _DashboardState();
}

class _DashboardState extends State<Dashboard> {
  late final PlantClient _c = PlantClient(widget.pairing);
  int _tab = 0;
  static const _titles = ['المعمل الآن', 'الصبّات', 'الخلطات', 'السجلات'];

  Future<void> _unpair() async {
    final ok = await showDialog<bool>(context: context, builder: (d) => AlertDialog(
      title: const Text('فصل الربط؟'), content: const Text('سيُحذف المفتاح من هذا الهاتف.'),
      actions: [TextButton(onPressed: () => Navigator.pop(d, false), child: const Text('إلغاء')), FilledButton(onPressed: () => Navigator.pop(d, true), child: const Text('فصل'))]));
    if (ok == true) await widget.onUnpair();
  }

  @override
  Widget build(BuildContext context) {
    final pages = [HomeTab(c: _c), BatchesTab(c: _c), RecipesTab(c: _c), LogsTab(c: _c)];
    return Scaffold(
      appBar: AppBar(title: Text('Propeton — ${_titles[_tab]}'), actions: [
        PopupMenuButton<String>(onSelected: (v) { if (v == 'unpair') _unpair(); }, itemBuilder: (_) => const [PopupMenuItem(value: 'unpair', child: Text('فصل الربط'))]),
      ]),
      body: IndexedStack(index: _tab, children: pages),
      bottomNavigationBar: NavigationBar(selectedIndex: _tab, onDestinationSelected: (i) => setState(() => _tab = i), destinations: const [
        NavigationDestination(icon: Icon(Icons.factory_outlined), label: 'الآن'),
        NavigationDestination(icon: Icon(Icons.local_shipping_outlined), label: 'الصبّات'),
        NavigationDestination(icon: Icon(Icons.science_outlined), label: 'الخلطات'),
        NavigationDestination(icon: Icon(Icons.history), label: 'السجلات'),
      ]),
    );
  }
}

// ---------- tab 1: live ----------
class HomeTab extends StatelessWidget {
  const HomeTab({super.key, required this.c});
  final PlantClient c;

  Future<Map<String, Map<String, dynamic>>> _load() async {
    final r = await Future.wait([c.get('/api/v1/status'), c.get('/api/v1/silos'), c.get('/api/v1/notifications'), c.get('/api/v1/maintenance/due'), c.get('/api/v1/batches/today')]);
    return {'st': r[0], 'si': r[1], 'no': r[2], 'ma': r[3], 'ba': r[4]};
  }

  @override
  Widget build(BuildContext context) => Loader<Map<String, Map<String, dynamic>>>(
        load: _load, every: const Duration(seconds: 5),
        builder: (ctx, d) {
          final st = d['st']!, silos = (d['si']!['silos'] as List), notes = (d['no']!['items'] as List), maint = (d['ma']!['items'] as List), w = st['weights'] as Map<String, dynamic>?;
          final on = st['plcConnected'] == true;
          return ListView(children: [
            card('المعمل', [
              kv('الاتصال بالـPLC', on ? 'متصل' : 'غير متصل', c: on ? Colors.greenAccent : Colors.redAccent),
              kv('المرحلة', '${st['phase']}'), kv('التقدم', '${(st['progressPercent'] as num).round()}%'),
              if (w != null) kv('الأوزان الحالية (كغ)', 'ركام ${w['aggregateKg']} • إسمنت ${w['cementKg']} • ماء ${w['waterKg']}'),
              if ((st['message'] as String).isNotEmpty) kv('رسالة', st['message'] as String),
              kv('آخر تحديث', fmtT(st['time'])),
            ]),
            card('صبّات اليوم', [kv('عدد الصبّات المكتملة', '${d['ba']!['batches']}'), kv('الحجم م³', '${d['ba']!['volumeM3']}')]),
            card('السيلوهات (تقدير دفتري)', [
              for (final x in silos) kv('سيلو ${x['silo']}', '${num1(x['balanceTons'], 2)} طن${x['batchesLeft'] == null ? '' : ' — ≈${x['batchesLeft']} صبّة'}', c: x['batchesLeft'] != null && (x['batchesLeft'] as int) < 5 ? Colors.amber : null),
            ]),
            card('تنبيهات فعّالة', [
              if (notes.isEmpty) kv('لا شيء', '', c: Colors.greenAccent),
              for (final n in notes) kv('${n['title']}', '${n['severity']}', c: sevColor('${n['severity']}')),
            ]),
            card('الصيانة المستحقة', [
              if (maint.isEmpty) kv('لا شيء', '', c: Colors.greenAccent),
              for (final m in maint) kv('${m['equipment']} — ${m['task']}', '${m['detail']}', c: m['state'] == 'Overdue' ? Colors.redAccent : Colors.amber),
            ]),
            const SizedBox(height: 16),
          ]);
        },
      );
}

// ---------- tab 2: batches ----------
class BatchesTab extends StatefulWidget {
  const BatchesTab({super.key, required this.c});
  final PlantClient c;
  @override
  State<BatchesTab> createState() => _BatchesTabState();
}

class _BatchesTabState extends State<BatchesTab> {
  int _days = 1;
  static const _opts = {1: 'اليوم', 7: '7 أيام', 30: '30 يوماً', 365: 'سنة'};

  @override
  Widget build(BuildContext context) => Column(children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(10, 8, 10, 0),
          child: Wrap(spacing: 8, children: [for (final e in _opts.entries) ChoiceChip(label: Text(e.value), selected: _days == e.key, onSelected: (_) => setState(() => _days = e.key))]),
        ),
        Expanded(
          child: Loader<Map<String, dynamic>>(
            key: ValueKey(_days),
            load: () => widget.c.get('/api/v1/batches?days=$_days&limit=500'), every: const Duration(seconds: 15),
            builder: (ctx, d) {
              final items = d['items'] as List;
              return ListView(children: [
                card('', [kv('عدد الصبّات', '${d['count']} (مكتملة ${d['completed']})'), kv('الحجم الإجمالي م³', '${d['volumeM3']}')]),
                if (items.isEmpty) const Padding(padding: EdgeInsets.all(30), child: Center(child: Text('لا صبّات في هذه الفترة'))),
                for (final b in items) _tile(ctx, b as Map<String, dynamic>),
                const SizedBox(height: 16),
              ]);
            },
          ),
        ),
      ]);

  Widget _tile(BuildContext ctx, Map<String, dynamic> b) {
    final g = b['grade'] as Map<String, dynamic>, dev = b['maxDeviationPct'] as num?;
    final who = [b['customer'], b['site']].where((e) => e != null && '$e'.isNotEmpty).join(' — ');
    return Card(
      margin: const EdgeInsets.fromLTRB(12, 4, 12, 4),
      child: ListTile(
        onTap: () => Navigator.push(ctx, MaterialPageRoute(builder: (_) => BatchDetail(c: widget.c, id: b['id'] as int, title: 'صبّة ${b['batchNo']}'))),
        title: Text('#${b['batchNo']} • ${b['recipe']} • ${num1(b['volumeM3'], 2)} م³'),
        subtitle: Text('${fmtDT(b['startedUtc'])}  •  ${statusAr('${b['status']}')}${who.isEmpty ? '' : '\n$who'}${g['cementKgPerM3'] == null ? '' : '\nعيار: ${num1(g['cementKgPerM3'], 0)} كغ إسمنت/م³'}'),
        isThreeLine: true,
        trailing: dev == null ? null : Column(mainAxisAlignment: MainAxisAlignment.center, children: [Text('${num1(dev)}%', style: TextStyle(color: devColor(dev), fontWeight: FontWeight.bold)), const Text('انحراف', style: TextStyle(fontSize: 10))]),
      ),
    );
  }
}

class BatchDetail extends StatelessWidget {
  const BatchDetail({super.key, required this.c, required this.id, required this.title});
  final PlantClient c;
  final int id;
  final String title;

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: Text(title)),
        body: Loader<Map<String, dynamic>>(
          load: () => c.get('/api/v1/batches/$id'),
          builder: (ctx, d) {
            final s = d['summary'] as Map<String, dynamic>, g = s['grade'] as Map<String, dynamic>, a = s['actualKg'] as Map<String, dynamic>, t = s['targetKg'] as Map<String, dynamic>, items = d['items'] as List;
            return ListView(children: [
              card('الصبّة', [
                kv('الرقم', '${s['batchNo']}'), kv('الخلطة', '${s['recipe']}'), kv('الحجم', '${num1(s['volumeM3'], 2)} م³'), kv('الحالة', statusAr('${s['status']}')),
                kv('البداية', fmtDT(s['startedUtc'])), kv('النهاية', fmtDT(s['endedUtc'])),
                if ('${s['customer']}'.isNotEmpty) kv('المشتري', '${s['customer']}'), if ('${s['site']}'.isNotEmpty) kv('الموقع', '${s['site']}'),
                if ('${s['truck']}'.isNotEmpty) kv('الشاحنة', '${s['truck']}'), if ('${s['driver']}'.isNotEmpty) kv('السائق', '${s['driver']}'), if ('${s['orderNo']}'.isNotEmpty) kv('الطلبية', '${s['orderNo']}'),
              ]),
              card('العيار (الفعلي)', [
                kv('إسمنت لكل م³', g['cementKgPerM3'] == null ? '-' : '${num1(g['cementKgPerM3'], 1)} كغ'),
                if (g['targetCementKgPerM3'] != null) kv('إسمنت لكل م³ (المطلوب)', '${num1(g['targetCementKgPerM3'], 1)} كغ'),
                kv('نسبة ماء/إسمنت', g['waterCementRatio'] == null ? '-' : '${g['waterCementRatio']}'),
                kv('أكبر انحراف عن المطلوب', s['maxDeviationPct'] == null ? '-' : '${num1(s['maxDeviationPct'])}%', c: devColor(s['maxDeviationPct'] as num?)),
              ]),
              card('المجاميع (كغ)', [
                kv('ركام', '${a['aggregates']}  (المطلوب ${t['aggregates'] ?? '-'})'), kv('إسمنت', '${a['cement']}  (المطلوب ${t['cement'] ?? '-'})'),
                kv('ماء', '${a['water']}  (المطلوب ${t['water'] ?? '-'})'), kv('إضافة', '${a['additive']}  (المطلوب ${t['additive'] ?? '-'})'),
              ]),
              card('تفاصيل المواد', [
                for (final i in items)
                  Padding(
                    padding: const EdgeInsets.symmetric(vertical: 5),
                    child: Row(children: [
                      Expanded(flex: 4, child: Text('${groupAr['${i['group']}'] ?? i['group']} — ${i['material']}')),
                      Expanded(flex: 2, child: Text(i['targetKg'] == null ? '-' : num1(i['targetKg'], 1), textAlign: TextAlign.center)),
                      Expanded(flex: 2, child: Text(num1(i['actualKg'], 1), textAlign: TextAlign.center)),
                      Expanded(flex: 2, child: Text(i['deviationPct'] == null ? '-' : '${num1(i['deviationPct'])}%', textAlign: TextAlign.end, style: TextStyle(color: devColor(i['deviationPct'] as num?), fontWeight: FontWeight.bold))),
                    ]),
                  ),
                const Divider(),
                const Row(children: [Expanded(flex: 4, child: Text('المادة', style: TextStyle(fontSize: 11))), Expanded(flex: 2, child: Text('مطلوب', textAlign: TextAlign.center, style: TextStyle(fontSize: 11))), Expanded(flex: 2, child: Text('فعلي', textAlign: TextAlign.center, style: TextStyle(fontSize: 11))), Expanded(flex: 2, child: Text('انحراف', textAlign: TextAlign.end, style: TextStyle(fontSize: 11)))]),
              ]),
              const SizedBox(height: 16),
            ]);
          },
        ),
      );
}

// ---------- tab 3: recipes ----------
class RecipesTab extends StatelessWidget {
  const RecipesTab({super.key, required this.c});
  final PlantClient c;

  String _l(dynamic l) => (l as List).map((e) => num1(e, 0)).join(' / ');

  @override
  Widget build(BuildContext context) => Loader<Map<String, dynamic>>(
        load: () => c.get('/api/v1/recipes'),
        builder: (ctx, d) {
          final items = d['items'] as List;
          if (items.isEmpty) return const Center(child: Text('لا خلطات'));
          return ListView(children: [
            for (final r in items)
              Card(
                margin: const EdgeInsets.fromLTRB(12, 4, 12, 4),
                child: ExpansionTile(
                  title: Text('${r['code']} — ${r['name']}'),
                  subtitle: Text('إسمنت ${num1((r['cementKg'] as List).fold<num>(0, (a, b) => a + (b as num)), 0)} كغ • ماء ${num1(r['waterKg'], 0)} كغ'),
                  childrenPadding: const EdgeInsets.fromLTRB(16, 0, 16, 12),
                  children: [
                    kv('ركام 1-4 (كغ)', _l(r['aggregatesKg'])), kv('إسمنت 1-4 (كغ)', _l(r['cementKg'])), kv('ماء (كغ)', num1(r['waterKg'], 1)),
                    kv('إضافة (كغ)', num1(r['additiveKg'], 2)), kv('المردود (م³)', num1(r['yieldM3'], 2)), kv('الوزن الكلي (كغ)', num1(r['totalKg'], 0)),
                  ],
                ),
              ),
            const SizedBox(height: 16),
          ]);
        },
      );
}

// ---------- tab 4: logs ----------
class LogsTab extends StatefulWidget {
  const LogsTab({super.key, required this.c});
  final PlantClient c;
  @override
  State<LogsTab> createState() => _LogsTabState();
}

class _LogsTabState extends State<LogsTab> {
  int _sel = 0;
  @override
  Widget build(BuildContext context) => Column(children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(10, 8, 10, 0),
          child: SegmentedButton<int>(segments: const [ButtonSegment(value: 0, label: Text('التنبيهات')), ButtonSegment(value: 1, label: Text('سجل الصيانة'))], selected: {_sel}, onSelectionChanged: (s) => setState(() => _sel = s.first)),
        ),
        Expanded(child: _sel == 0 ? _alerts() : _maint()),
      ]);

  Widget _alerts() => Loader<Map<String, dynamic>>(
        key: const ValueKey('alerts'), load: () => widget.c.get('/api/v1/notifications?all=1&limit=300'),
        builder: (ctx, d) {
          final items = d['items'] as List;
          return ListView(children: [
            for (final n in items)
              Card(
                margin: const EdgeInsets.fromLTRB(12, 4, 12, 4),
                child: ListTile(
                  leading: Icon(n['active'] == true ? Icons.notifications_active : Icons.notifications_none, color: sevColor('${n['severity']}')),
                  title: Text('${n['title']}'),
                  subtitle: Text('${n['message']}\nأول ظهور ${fmtDT(n['firstSeen'])} • آخر ${fmtDT(n['lastSeen'])} • ${n['occurrences']} مرة${n['acknowledged'] == true ? ' • استُلم' : ''}'),
                  isThreeLine: true,
                ),
              ),
            if (items.isEmpty) const Padding(padding: EdgeInsets.all(30), child: Center(child: Text('لا تنبيهات'))),
            const SizedBox(height: 16),
          ]);
        },
      );

  Widget _maint() => Loader<Map<String, dynamic>>(
        key: const ValueKey('maint'), load: () => widget.c.get('/api/v1/maintenance/log?limit=200'),
        builder: (ctx, d) {
          final items = d['items'] as List;
          const kinds = {'Lubrication': 'تشحيم', 'Service': 'صيانة دورية', 'Repair': 'إصلاح', 'PartReplacement': 'استبدال قطعة', 'Inspection': 'فحص', 'Calibration': 'معايرة'};
          return ListView(children: [
            for (final e in items)
              Card(
                margin: const EdgeInsets.fromLTRB(12, 4, 12, 4),
                child: Padding(
                  padding: const EdgeInsets.all(12),
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text('${e['equipment']} — ${kinds['${e['kind']}'] ?? e['kind']}', style: const TextStyle(fontWeight: FontWeight.bold)),
                    Text('${fmtDT(e['performedAt'])} • الفني: ${e['technician']}${(e['downtimeMin'] as int) > 0 ? ' • توقف ${e['downtimeMin']} د' : ''}', style: const TextStyle(fontSize: 12)),
                    if ('${e['description']}'.isNotEmpty) Padding(padding: const EdgeInsets.only(top: 4), child: Text('${e['description']}')),
                    if ('${e['lubricant']}'.isNotEmpty || '${e['lubePoint']}'.isNotEmpty) Text('تشحيم: ${e['lubePoint']} ${e['lubricant']}'),
                    for (final p in (e['parts'] as List)) Text('• ${p['name']}${'${p['partNo']}'.isEmpty ? '' : ' [${p['partNo']}]'} × ${p['qty']} ${p['unit']}'),
                  ]),
                ),
              ),
            if (items.isEmpty) const Padding(padding: EdgeInsets.all(30), child: Center(child: Text('لا سجلات صيانة'))),
            const SizedBox(height: 16),
          ]);
        },
      );
}
