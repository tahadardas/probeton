using Propeton.Infrastructure.Diagnostics;
using Propeton.Infrastructure.Database;
using Propeton.Infrastructure.Plc;
using Propeton.Domain;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Propeton.Infrastructure.Security;
using Propeton.Infrastructure.Reports;

var errors = new List<string>();
void Check(bool ok,string description) { Console.WriteLine((ok ? "PASS " : "FAIL ")+description); if(!ok) errors.Add(description); }
string f=OmronHostLinkCodec.BuildDmReadFrame(0,0,1);
Check(OmronHostLinkCodec.VerifyFcs(f),"HostLink FCS self check");
Check(!OmronHostLinkCodec.VerifyFcs(f.Replace("RD", "WD")),"Tampered frame rejected");
Check(f.StartsWith("@00RD00000001") && f.EndsWith("*\r"),"Read-only frame layout");
var file=Path.Combine(Path.GetTempPath(),"propeton-smoke-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
 var s=new SqlitePlantStore(file);s.Initialize();s.Initialize();
 Check(s.Count("recipes")==0 && s.Count("production_batches")==0,"Fresh database has no demo recipes or batches");
 try { PhysicalPlcGuard.RejectUnverifiedCommand("MURTBAS",VerificationStatus.Candidate); errors.Add("Write guard did not reject"); }
 catch (InvalidOperationException) { Check(true,"Unverified hardware command blocked"); }
} finally { SqliteConnectionCleanup(file); }
void SqliteConnectionCleanup(string f) { foreach(var x in new[]{f,f+"-wal",f+"-shm"}) { try{File.Delete(x);}catch{} } }

// ---------- PlcAddress ----------
Check(PlcAddress.Parse("59.02") == new PlcAddress(PlcArea.Cio,59,2),"Address: CIO bit 59.02");
Check(PlcAddress.Parse("D576") == new PlcAddress(PlcArea.Dm,576,-1),"Address: DM word D576");
Check(PlcAddress.Parse("A502.00").Area==PlcArea.Aux && PlcAddress.Parse("CF007").Area==PlcArea.ConditionFlag,"Address: aux and condition-flag areas");
Check(!PlcAddress.TryParse("59.16",out _) && !PlcAddress.TryParse("X12",out _) && !PlcAddress.TryParse("",out _),"Address: invalid forms rejected");
Check(PlcAddress.Parse("59.05").ToString()=="59.05" && PlcAddress.Parse("D1416").ToString()=="D1416","Address: round trip");
Check(PlcAddress.FromLegacyCioBit(59,16).ToString()=="59.00" && PlcAddress.FromLegacyCioBit(59,11).ToString()=="59.05","Address: legacy MSB-first bit mapping");
// ---------- Tag catalog (read from CXT export) ----------
var cat = TagCatalog.LoadEmbedded();
Check(cat.Tags.Count==2208,"Catalog: 2208 named PLC symbols");
Check(cat.Get("MURTBAS").Address.ToString()=="D576" && cat.Get("MURTBAS").DataType=="UINT","Catalog: MURTBAS = D576 UINT");
Check(cat.Get("MURTSON").Address.ToString()=="59.00" && cat.Get("MPLCBAS").Address.ToString()=="59.02" && cat.Get("MUPDATE").Address.ToString()=="59.05","Catalog: handshake bits");
Check(cat.Get("AG1BUF").WordCount==2 && cat.Get("BCD208").IsBcd,"Catalog: DINT is 2 words, BCD flagged");
Check(cat.Tags.All(t=>!t.WriteAllowed),"Catalog: no tag is write-enabled");
Check(cat.Tags.Count(t=>t.Direction==TagDirection.PcToPlcPerPlcComment)==75,"Catalog: 75 tags commented 'M TO PLC' in the PLC project");
Check(cat.Tags.Count(t=>t.Evidence==TagEvidence.CxtAndLegacyMatch)==258,"Catalog: 258 tags match legacy name+address");
int legacyOk=0,legacyChecked=0;
foreach(var t in cat.Tags.Where(t=>t.Evidence==TagEvidence.CxtAndLegacyMatch && t.LegacyReference!=null)){
  var m=Regex.Match(t.LegacyReference!,@"OM=(\d+)/(\d*)"); if(!m.Success) continue; legacyChecked++;
  var expected = m.Groups[2].Value.Length>0 ? PlcAddress.FromLegacyCioBit(int.Parse(m.Groups[1].Value),int.Parse(m.Groups[2].Value)) : new PlcAddress(PlcArea.Dm,int.Parse(m.Groups[1].Value),-1);
  if(expected==t.Address) legacyOk++;
}
Check(legacyChecked==258 && legacyOk==258,"Catalog: legacy OM_ADR/OM_BITNUM rule reproduces all 258 matched addresses");
// ---------- Equipment diagnostics — historical reference only, never live PLC ----------
var reference04 = EquipmentDiagnostics.LoadHistorical04TAddresses();
Check(reference04["M2BANT"] == "D604" && reference04["AG1OLC"] == "D128" && reference04["MMIXSTR"] == "D589",
    "Diagnostics: exact sample addresses extracted from historical PI150-04T CXT");
Check(EquipmentDiagnostics.Catalog.Any(d => d.Id=="belt") && EquipmentDiagnostics.Catalog.Any(d => d.Id=="agg_scale") &&
      EquipmentDiagnostics.Catalog.Any(d => d.Id=="safety") && EquipmentDiagnostics.Catalog.Any(d => d.Id=="mixer"),
    "Diagnostics: conveyor, weighing, safety and disabled mixer covered");
{ var ws = new WeightScale(0.28125m, 0.046875m, 0.028125m, 0m, 1);
  Check(ws.ToUnits(WeightKind.Aggregate, 432) == 1536 && ws.ToUnits(WeightKind.Cement, 55) == 1173 && ws.ToUnits(WeightKind.Water, 27) == 960 && ws.ToUnits(WeightKind.Additive, 5) is null,
    "Weights: kg -> PLC words per scale (432kg=1536, 55kg=1173, 27kg=960; uncalibrated scale falls back)");
  Check(ws.ToKg(WeightKind.Aggregate, 1536) == 432m && ws.ToKg(WeightKind.Cement, 1173) == 54.984375m && Math.Round(ws.ToKg(WeightKind.Water, 568), 0) == 16m && WeightScale.KindOf("DARACM1") == WeightKind.Cement && WeightScale.KindOf("AG1DARA") == WeightKind.Aggregate && WeightScale.KindOf("SU1OLC") == WeightKind.Water,
    "Weights: PLC words -> kg (1536=432kg, 568 water=16kg) and tag kinds"); }
Check(EquipmentDiagnostics.Catalog.All(d => d.SymbolNames.All(reference04.ContainsKey)), "Diagnostics: every listed symbol exists in 04T reference");
Check(EquipmentDiagnostics.CheckHistoricalDefinition(EquipmentDiagnostics.Catalog.Single(d=>d.Id=="mixer"),cat,reference04).Verdict==DiagnosticVerdict.MixerOutOfService,
    "Diagnostics: PC mixer commands stay disabled (mixer runs from the PLC ladder)");
Check(EquipmentDiagnostics.CheckHistoricalDefinition(EquipmentDiagnostics.Catalog.Single(d=>d.Id=="belt"),cat,reference04).Verdict==DiagnosticVerdict.HistoricalSymbolMatch,
    "Diagnostics: historical symbol comparison (explicitly not a hardware test)");
var diagdb=Path.Combine(Path.GetTempPath(),"propeton-diag-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
 var s = new SqlitePlantStore(diagdb); s.Initialize();
 var e=EquipmentDiagnostics.CheckHistoricalDefinition(EquipmentDiagnostics.Catalog.Single(d=>d.Id=="belt"),cat,reference04);
 s.RecordOfflineDiagnostic(e);
 Check(s.Count("equipment_diagnostic_runs")==1, "Diagnostics: results audited in SQLite");
 bool rejected=false;
 try { s.RecordOfflineDiagnostic(e with { PhysicalTestPerformed=true }); }catch(InvalidOperationException){rejected=true;}
 Check(rejected, "Diagnostics: offline audit does not accept an asserted physical test");
} finally { SqliteConnectionCleanup(diagdb); }

// ---------- Batch state machine on ladder simulator ----------
async Task<(List<BatchState> states,BatchStateMachine sm,LadderSimulatedPlc plc)> RunScenario(LadderScenario sc,int ticks){
  var plc=new LadderSimulatedPlc(cat,sc); var rd=new BatchSignalReader(plc,cat); var sm=new BatchStateMachine(); var seen=new List<BatchState>();
  sm.Transitioned+=t=>seen.Add(t.To); var now=DateTimeOffset.UtcNow;
  plc.RequestStart();
  for(int i=0;i<ticks;i++){ sm.Observe(await rd.ReadAsync(),now.AddSeconds(i)); plc.Tick(); }
  sm.Observe(await rd.ReadAsync(),now.AddSeconds(ticks)); return (seen,sm,plc);
}
var normal=await RunScenario(new LadderScenario(),24);
Check(string.Join(",",normal.states)=="StartRequested,Started,Running,Ended,Completed,Idle","Batch: 04T sequence (MURTSON before MURTBIT, PC reset clears) observed in order");
Check(!normal.states.Contains(BatchState.Discharged),"Batch: 04T never shows MURTBIT without MURTSON");
Check(normal.sm.NextBatchRequests==1,"Batch: exactly one MUPDATE next-batch request counted");
var waiting=await RunScenario(new LadderScenario(WaitAtTick:4,WaitTicks:3),24);
Check(waiting.states.Contains(BatchState.Waiting) && waiting.states.SkipWhile(x=>x!=BatchState.Waiting).Skip(1).First()==BatchState.Running && waiting.states.Contains(BatchState.Ended) && waiting.sm.State==BatchState.Idle,"Batch: wait (MPLCBEK) then resume then end then PLC clears after PC reset");
var nomix=await RunScenario(new LadderScenario(MixerFeedback:false,AutoResetAfterEnd:false),24);
Check(nomix.states.Contains(BatchState.Ended) && !nomix.states.Contains(BatchState.Completed) && nomix.sm.State==BatchState.Ended,"Mixer: without door-closed feedback MURTBIT never sets (MAIN#582); a PC that waits for it would hang - field verification needed");
{ // connection loss: never auto-complete
  var plc=new LadderSimulatedPlc(cat,new LadderScenario(AutoResetAfterEnd:false)); var rd=new BatchSignalReader(plc,cat); var sm=new BatchStateMachine(); var t0=DateTimeOffset.UtcNow;
  plc.RequestStart(); for(int i=0;i<4;i++){ sm.Observe(await rd.ReadAsync(),t0); plc.Tick(); }
  Check(sm.State==BatchState.Running,"Batch: running before link loss");
  plc.SetLink(false); sm.Observe(await rd.ReadAsync(),t0);
  Check(sm.State==BatchState.UnknownUntilReconciled,"Batch: stale signals -> UnknownUntilReconciled");
  for(int i=0;i<30;i++) plc.Tick(); // PLC finishes while the link is down
  plc.SetLink(true); sm.Observe(await rd.ReadAsync(),t0);
  Check(sm.State==BatchState.UnknownUntilReconciled,"Batch: link back does not auto-resume or auto-complete");
  sm.Reconcile(await rd.ReadAsync(),t0); Check(sm.State==BatchState.Completed,"Batch: explicit reconcile reads the real PLC state");
  plc.SetLink(false); bool threw=false; try{ sm.Reconcile(await rd.ReadAsync(),t0);}catch(InvalidOperationException){threw=true;}
  Check(threw,"Batch: reconcile refuses a stale reading");
}
Check(typeof(ITagReader).GetMethods().All(m=>!m.Name.Contains("Write",StringComparison.OrdinalIgnoreCase)),"Safety: ITagReader has no write member");
Check(new[]{typeof(LadderSimulatedPlc),typeof(BatchSignalReader)}.SelectMany(t=>t.GetMethods()).All(m=>!m.Name.StartsWith("Write",StringComparison.Ordinal)),"Safety: no public Write* methods in PLC layer");
// ---------- SQLite migrations / catalog import ----------
var f2=Path.Combine(Path.GetTempPath(),"propeton-mig-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
  var s2=new SqlitePlantStore(f2); var r1=s2.Initialize();
  Check(s2.SchemaVersion()==SqliteMigrator.LatestVersion && r1.Applied.SequenceEqual(new[]{1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21}),"Migrations: fresh database reaches latest version");
  var r2=s2.Initialize(); Check(r2.Applied.Count==0,"Migrations: second run applies nothing");
  Check(s2.ImportTagCatalog(cat,"CXT:PI150-04T")==2208 && s2.Count("plc_tags")==2208,"Import: 2208 tags stored");
  s2.ImportTagCatalog(cat,"CXT:PI150-04T"); Check(s2.Count("plc_tags")==2208,"Import: idempotent");
  var hit=s2.SearchTags("MURTSON"); Check(hit.Any(h=>h.Name=="MURTSON" && h.Address=="59.00"),"Import: tag searchable with address");
  bool blocked=false;
  using(var raw=new SqliteConnection("Data Source="+f2)){ raw.Open(); using var cmd=raw.CreateCommand(); cmd.CommandText="UPDATE plc_tags SET access_policy='READ_WRITE' WHERE nickname='MURTBAS'";
    try{cmd.ExecuteNonQuery();}catch(SqliteException){blocked=true;} }
  Check(blocked,"Safety: database trigger refuses write access policy on tags");
  s2.RecordBatchTransition(null,new BatchTransition(DateTimeOffset.UtcNow,BatchState.Idle,BatchState.Started,"test"),"SIMULATOR","Simulator");
  Check(s2.GetBatchTransitions().Count==1,"Batch events persisted");
  bool badSrc=false; try{ s2.RecordBatchTransition(null,new BatchTransition(DateTimeOffset.UtcNow,BatchState.Idle,BatchState.Started,"x"),"PC_COMMAND","x"); }catch(ArgumentException){badSrc=true;}
  Check(badSrc,"Safety: transition source limited to SIMULATOR/PLC_OBSERVED");
  var bk=Path.Combine(Path.GetTempPath(),"propeton-bk-"+Guid.NewGuid().ToString("N")+".sqlite"); s2.Backup(bk);
  Check(new SqlitePlantStore(bk).Count("plc_tags")==2208,"Backup: online backup holds the same data and passes integrity_check");
  foreach(var x in new[]{bk,bk+"-wal",bk+"-shm"}){try{File.Delete(x);}catch{}}
} finally { foreach(var x in new[]{f2,f2+"-wal",f2+"-shm"}){try{File.Delete(x);}catch{}} }
// upgrade an old v1 database that already contains data
var f3=Path.Combine(Path.GetTempPath(),"propeton-old-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
  using(var old=new SqliteConnection("Data Source="+f3)){ old.Open();
    using var rs=typeof(SqlitePlantStore).Assembly.GetManifestResourceStream("Propeton.Infrastructure.Database.schema.sql")!; using var sr=new StreamReader(rs);
    using var c1=old.CreateCommand(); c1.CommandText=sr.ReadToEnd()+"; INSERT INTO schema_migrations(version) VALUES(1); INSERT INTO recipes(code,name,aggregates_kg_m3,cement_kg_m3,water_kg_m3,additive_g_m3,is_demo,created_at) VALUES('OLD-1','old',1,1,1,0,0,CURRENT_TIMESTAMP); INSERT INTO production_batches(number,recipe_code,quantity_m3_milli,status,created_at,is_demo) VALUES('SIM-X','SIM-C25',1000,'SIMULATED',CURRENT_TIMESTAMP,1); INSERT INTO batch_phases(batch_id,phase,started_at,source) VALUES(1,'x',CURRENT_TIMESTAMP,'SIM');"; c1.ExecuteNonQuery(); }
  SqliteConnection.ClearAllPools();
  var s3=new SqlitePlantStore(f3); var up=s3.Initialize();
  Check(up.Applied.SequenceEqual(new[]{2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21}) && up.BackupFile!=null && File.Exists(up.BackupFile),"Migrations: upgrade of existing database takes a backup first");
  Check(s3.GetRecipes().Any(r=>r.Code=="OLD-1") && !s3.GetRecipes().Any(r=>r.Code=="SIM-C25"),"Migrations: existing data preserved, demo recipe purged");
  if(up.BackupFile!=null) foreach(var x in new[]{up.BackupFile}){try{File.Delete(x);}catch{}}
} finally { SqliteConnection.ClearAllPools(); foreach(var x in new[]{f3,f3+"-wal",f3+"-shm"}){try{File.Delete(x);}catch{}} }

// upgrade v12 counter semantics: old batches_done meant "start sent"; v13 rebuilds actual completion from consumption
var f13=Path.Combine(Path.GetTempPath(),"propeton-v12-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
  using(var old=new SqliteConnection("Data Source="+f13)){ old.Open(); using var q=old.CreateCommand();
    q.CommandText=@"CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY,applied_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
INSERT INTO schema_migrations(version) VALUES(1),(2),(3),(4),(5),(6),(7),(8),(9),(10),(11),(12);
CREATE TABLE live_batches(id INTEGER PRIMARY KEY,batches_requested INTEGER NOT NULL,batches_done INTEGER NOT NULL DEFAULT 0);
CREATE TABLE batch_consumption(id INTEGER PRIMARY KEY,live_batch_id INTEGER,batch_no INTEGER,status TEXT,started_at TEXT);
CREATE TABLE recipe_forms(id INTEGER PRIMARY KEY,number INTEGER);
INSERT INTO live_batches(id,batches_requested,batches_done) VALUES(1,3,2);
INSERT INTO batch_consumption(live_batch_id,batch_no,status) VALUES(1,1,'COMPLETE');"; q.ExecuteNonQuery(); }
  SqliteConnection.ClearAllPools(); var s13=new SqlitePlantStore(f13); var m13=s13.Initialize();
  using var check13=new SqliteConnection("Data Source="+f13); check13.Open(); using var q13=check13.CreateCommand(); q13.CommandText="SELECT batches_started||','||batches_done FROM live_batches WHERE id=1";
  Check(m13.Applied.SequenceEqual(new[]{13,14,15,16,17,18,19,20,21}) && Convert.ToString(q13.ExecuteScalar())=="2,1","Migrations: v13 preserves started=2 and rebuilds completed=1 from durable records");
} finally { SqliteConnection.ClearAllPools(); foreach(var x in new[]{f13,f13+"-wal",f13+"-shm",f13+".pre-v13.bak"}){try{File.Delete(x);}catch{}} }

// ---------- Settings & notifications ----------
var f4=Path.Combine(Path.GetTempPath(),"propeton-set-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
  var s4=new SqlitePlantStore(f4); s4.Initialize(); var set=new SettingsService(s4);
  { var fine=Propeton.Infrastructure.Plc.RecipeDownloadPlan.ParamsFrom(set); int exp=(int)(Propeton.Infrastructure.Database.WeightScaleSettings.Read(set).ToUnits(Propeton.Domain.WeightKind.Aggregate,250m) ?? 250m*set.GetInt("recipe.plc_weight_scale"));
    Check(exp>0 && Enumerable.Range(482,6).All(w=>fine.ParamWords[w]==exp),"Recipe: fine-weighing D482..D487 default = 250 kg in scale units (0 kept both aggregate gates open to the target -> overweight)"); }
    {
        int f0 = WeightAutoTune.Baseline;
        int fUp = WeightAutoTune.NextFine(f0, 60m, 1450m);
        Check(fUp > f0 && fUp <= 600 && fUp <= (int)(1450m * 0.4m), "AutoTune: overshoot raises the fine-weigh value, clamped to a fraction of the dose");
        int fHuge = WeightAutoTune.NextFine(590, 5000m, 1450m);
        Check(fHuge <= (int)(1450m * 0.4m) && fHuge >= WeightAutoTune.FloorKg, "AutoTune: a wild overshoot cannot push the value past the clamp");
        int v = 250; for (int i = 0; i < 40; i++) v = WeightAutoTune.NextFine(v, 0m, 1450m);
        Check(v == WeightAutoTune.Baseline, "AutoTune: with no overshoot it settles back to the baseline (does not drift)");
        int small = WeightAutoTune.NextFine(250, 20m, 30m);
        Check(small == WeightAutoTune.FloorKg, "AutoTune: on a tiny dose the value is held at the floor, never above the dose");
    }
  Check(SettingsCatalog.All.Select(x=>x.Key).Distinct().Count()==SettingsCatalog.All.Count,"Settings: keys unique");
  Check(SettingsCatalog.All.All(d=>SettingsCatalog.Validate(d,d.Default)==null),"Settings: every default is valid");
  {
    var shown=SettingsCatalog.All.Where(d=>!SettingsLayout.IsHidden(d)).ToList();
    Check(shown.All(d=>SettingsLayout.Place(d) is not null),"Layout: every setting is placed");
    Check(shown.All(d=>SettingsLayout.Place(d)!.Value.Section<SettingsLayout.Sections.Count-1),"Layout: nothing falls into the catch-all section ("+string.Join(",",shown.Where(d=>SettingsLayout.Place(d)!.Value.Section==SettingsLayout.Sections.Count-1).Select(d=>d.Key))+")");
    Check(SettingsCatalog.All.Where(d=>d.Key.StartsWith("plc.time.d")).All(d=>SettingsLayout.Place(d)!.Value.Section==0)&&SettingsCatalog.All.Where(d=>d.Key.StartsWith("backup.")).All(d=>SettingsLayout.Place(d)!.Value.Section==1),"Layout: PLC time words are in the times section, backup schedule in the schedules section");
    Check(new[]{"عام","الإنتاج","الوزن والتفاوت","السيلوهات والمواد","الاتصال بالـPLC","الخلاط","الإشعارات والتنبيهات","العرض","النسخ الاحتياطي","الأمان","أزمنة PLC","المخزون والصيانة","الربط الخارجي (قراءة فقط)"}.All(c=>SettingsLayout.SectionOfCategory(c)>=0),"Layout: every old category name (menu links) still opens a section");
  }
  Check(set.Set("production.mix_time_s","90")==null && set.GetInt("production.mix_time_s")==90,"Settings: valid change persisted");
  Check(set.Set("production.mix_time_s","9999")!=null && set.GetInt("production.mix_time_s")==90,"Settings: out-of-range rejected, value kept");
  Check(set.Set("production.mix_time_s","abc")!=null,"Settings: non-numeric rejected");
  Check(set.Set("plc.mode","Simulator")!=null && set.Get("plc.mode")=="Control" && set.Set("plc.mode","ReadOnly")==null && set.Get("plc.mode")=="ReadOnly","Safety: plc.mode accepts only ReadOnly/Control (no simulator mode)");
  Check(set.Set("mixer.status","MIXER_ENABLED")!=null && set.Get("mixer.status")=="MIXER_IN_SERVICE","Safety: mixer status cannot be changed");
  Check(set.Set("plc.baud","12345")!=null,"Settings: choice must be from list");
  var set2=new SettingsService(s4); Check(set2.GetInt("production.mix_time_s")==90,"Settings: survive restart");
  Check(s4.GetSettingAudit().Any(a=>a.Key=="production.mix_time_s" && a.New=="90" && a.Old=="45"),"Settings: change audited with old/new value");
  set.Reset("production.mix_time_s"); Check(set.GetInt("production.mix_time_s")==45,"Settings: reset to default");
  var json=set.ExportJson(); Check(!json.Contains("mixer.status"),"Settings: locked keys not exported");
  Check(set.ImportJson("{\"format\":\"propeton-settings-v1\",\"values\":{\"production.mix_time_s\":\"70\",\"mixer.status\":\"MIXER_ENABLED\"}}").Count>0 && set.GetInt("production.mix_time_s")==45,"Settings: import is all-or-nothing and refuses locked keys");
  Check(set.ImportJson("{\"format\":\"propeton-settings-v1\",\"values\":{\"production.mix_time_s\":\"70\"}}").Count==0 && set.GetInt("production.mix_time_s")==70,"Settings: valid import applied");
  var snap=new PlantSnapshot(DateTimeOffset.UtcNow,false,"SIMULATOR",ProductionPhase.Idle,0,0,0,0,1765,0,"");
  var ctx=new AlarmContext(true,"PI150-04T",100m,null,7,false);
  var al=AlarmRules.Evaluate(snap,ctx);
  Check(al.Any(a=>a.Code=="MIXER_UNVERIFIED") && al.Any(a=>a.Code=="PROFILE_04T_RISK") && al.Any(a=>a.Code=="BACKUP_OLD"),"Alarms: standing warnings (mixer, 04T risk, backup)");
  Check(!AlarmRules.Evaluate(snap,ctx with{ReferenceProfile="PI150-01T"}).Any(a=>a.Code=="PROFILE_04T_RISK"),"Alarms: 04T risk only for 04T");
  Check(AlarmRules.Evaluate(snap with{Phase=ProductionPhase.UnknownUntilReconciled},ctx).Any(a=>a.Code=="BATCH_UNKNOWN" && a.Severity==Severity.Critical),"Alarms: UnknownUntilReconciled is critical");
  Check(AlarmRules.Evaluate(snap,ctx with{AggregateSplitSum=90m}).Any(a=>a.Code=="SETTINGS_SPLIT_SUM"),"Alarms: split sum != 100 flagged");
  var live=snap with{Connected=true,Mode="LIVE"};
  Check(OperationalNotificationRules.EvaluateTransition(snap,live).Single().Code=="PLC_CONNECTED","Notifications: reconnect produces one operator event");
  Check(OperationalNotificationRules.EvaluateTransition(live,live with{Phase=ProductionPhase.Preparing}).Single().Code=="BATCH_STARTED","Notifications: batch start is announced");
  Check(al.Single(a=>a.Code=="PROFILE_04T_RISK").Severity==Severity.Info,"False alarm: the standing 04T note does not pop up at every start");
  Check(!OperationalNotificationRules.EvaluateTransition(live,live with{Phase=ProductionPhase.Preparing}).Single().Message.Contains("قَبِل"),"False alarm: a start request is not announced as accepted");
  { var g=new LinkLossGrace(); var t=DateTimeOffset.UnixEpoch;
    Check(g.Lost(false,t),"Link: never connected is reported at once");
    Check(!g.Lost(true,t) && !g.Lost(false,t.AddSeconds(1)) && !g.Lost(false,t.AddSeconds(5)) && g.Lost(false,t.AddSeconds(6)),"False alarm: one missed reading is not a lost link; 5 s of silence is");
    Check(!g.Lost(true,t.AddSeconds(7)) && !g.Lost(false,t.AddSeconds(8)),"Link: the allowance starts again after it returns"); }
  Check(OperationalNotificationRules.EvaluateTransition(live with{Phase=ProductionPhase.Weighing},live with{Phase=ProductionPhase.Paused}).Single() is {Code:"BATCH_PAUSED",Severity:Severity.Warning},"Notifications: pause is a warning");
  Check(OperationalNotificationRules.EvaluateTransition(live with{Phase=ProductionPhase.Paused},live with{Phase=ProductionPhase.Weighing}).Single().Code=="BATCH_RESUMED","Notifications: resume explicitly says the same batch continues");
  var fresh1=s4.SyncAlarms(al); var fresh2=s4.SyncAlarms(al);
  Check(fresh1.Count==al.Count && fresh2.Count==0,"Notifications: new alarms reported once");
  Check(s4.GetNotifications(true).All(n=>n.Occurrences==2),"Notifications: repeat increments counter, no duplicate rows");
  Check(s4.UnacknowledgedCount()==al.Count && s4.AcknowledgeNotification((int?)null,"t")==al.Count && s4.UnacknowledgedCount()==0,"Notifications: acknowledge");
  var eventId=s4.RecordNotificationEvent(new DesiredAlarm("TEST_EVENT",Severity.Info,"اكتملت العملية","حُفظت بنجاح"));
  Check(s4.GetNotifications(false).Any(n=>n.Id==eventId && !n.Active && n.Title.Contains("اكتملت")) && s4.UnacknowledgedCount()==0,"Notifications: transient events are Arabic-safe history and never count as active alarms");
  s4.SyncAlarms(new List<DesiredAlarm>()); Check(s4.GetNotifications(true).Count==0 && s4.GetNotifications(false).Count==al.Count+1,"Notifications: cleared alarms and transient events stay in history");
} finally { SqliteConnection.ClearAllPools(); foreach(var x in new[]{f4,f4+"-wal",f4+"-shm"}){try{File.Delete(x);}catch{}} }

// ---------- legacy INI import ----------
var ini=LegacyIni.Parse("[CPU]\r\nMark=OMRON\r\n[OMRON]\r\nPort=6\r\nSettings=19200,E,7,2\r\nInBufferSize=16384\r\nOutBufferSize=8192\r\nCheckFreq=3000\r\nDelayBeforeStart=100\r\nSeqDelay=100\r\nWaitInComingDataDelay=25000\r\nAdres=00\r\nDHigh=65536\r\nDLow=32767\r\n[TIMER]\r\nAnimasyon=3000\r\n[Sirket]\r\nAdi=PI150B 1\r\n");
Check(ini.Values["plc.com_port"]=="COM6" && ini.Values["plc.baud"]=="19200" && ini.Values["plc.parity"]=="E" && ini.Values["plc.data_bits"]=="7" && ini.Values["plc.stop_bits"]=="2" && ini.Values["plc.unit_no"]=="0","Legacy INI: [OMRON] port and serial parameters parsed");
Check(SettingsCatalog.All.Where(d=>ini.Values.ContainsKey(d.Key)).All(d=>d.Default==ini.Values[d.Key]),"Legacy INI: catalog defaults equal the values PROBETON.INI uses");
Check(LegacyIni.Parse("[OMRON]\r\nSettings=19200,X,7,2\r\n").Notes.Any(n=>n.Contains("plc.parity")),"Legacy INI: invalid value rejected with a note");

// ---------- Host Link read-only gateway (tested against a SIMULATED device only) ----------
{
  string c1=HostLink.BuildRead(0,HostLinkArea.Dm,576,1);
  byte x=0; foreach(char ch in c1[..^4]) x^=(byte)ch;
  Check(c1.StartsWith("@00RD05760001") && c1.EndsWith(x.ToString("X2")+"*\r"),"HostLink: RD frame layout and FCS (XOR of all chars from '@')");
  Check(HostLink.IsReadOnlyCommandFrame(c1,out _) && HostLink.IsReadOnlyCommandFrame(HostLink.BuildRead(0,HostLinkArea.Cio,59,1),out _),"HostLink guard: RD/RR accepted");
  foreach(var bad in new[]{"@00WD05760001","@00WR00590001","@00SC02","@00KS","@00MM","@00FA0000000000101","@00RR0059000"})
    Check(!HostLink.IsReadOnlyCommandFrame(OmronHostLinkCodec.AddFcs(bad),out _),"HostLink guard: refuses "+bad[3..5]);
  Check(!HostLink.IsReadOnlyCommandFrame(c1.Replace("RD","WD"),out _),"HostLink guard: refuses tampered frame (bad FCS)");
  var cat2=TagCatalog.LoadEmbedded();
  var plc=new LoopbackPlc(); plc.Mem[(HostLinkArea.Dm,576)]=7; plc.Mem[(HostLinkArea.Cio,59)]=0b100;
  var rd=new HostLinkTagReader(plc,cat2,0,TimeSpan.FromMilliseconds(200));
  var vals=await rd.ReadAsync(new[]{"MURTBAS","MPLCBAS","MSTART"});
  Check(vals["MURTBAS"].Value==7 && vals["MPLCBAS"].Value==1 && vals["MSTART"].Value==0 && vals["MURTBAS"].Quality==SignalQuality.Fresh,"Gateway: reads DM word and CIO bits through Host Link frames");
  Check(plc.Sent.All(f=>HostLink.IsReadOnlyCommandFrame(f,out _)) && plc.Sent.Count==2,"Gateway: only read frames sent; word 59 read once for two bits");
  plc.Mode=LoopbackPlc.Failure.Timeout; var before=plc.Sent.Count; var v2=await rd.ReadAsync(new[]{"MURTBAS"});
  Check(v2["MURTBAS"].Quality==SignalQuality.Stale && v2["MURTBAS"].Value==7 && plc.Sent.Count==before+1,"Gateway: timeout -> Stale last value, exactly one attempt (no auto-retry)");
  var rd2=new HostLinkTagReader(plc,cat2,0,TimeSpan.FromMilliseconds(200)); var v3=await rd2.ReadAsync(new[]{"MURTBAS"});
  Check(v3["MURTBAS"].Quality==SignalQuality.Unverified && rd2.LastError!=null,"Gateway: first-ever failure -> Unverified, error kept");
  plc.Mode=LoopbackPlc.Failure.BadFcs; Check((await rd.ReadAsync(new[]{"MURTBAS"}))["MURTBAS"].Quality!=SignalQuality.Fresh,"Gateway: corrupted response rejected");
  plc.Mode=LoopbackPlc.Failure.EndCode04; Check((await rd.ReadAsync(new[]{"MURTBAS"}))["MURTBAS"].Quality!=SignalQuality.Fresh && rd.LastError!.Contains("04"),"Gateway: PLC end code error surfaced");
  bool refused=false; try{ SerialTransportFactory.CreateApprovedReadOnly(new SerialSettings("COM6",19200,'E',7,2),new ReadOnlyApproval("","","",DateTimeOffset.UtcNow)); }catch(InvalidOperationException){refused=true;}
  Check(refused,"Safety: real serial transport impossible without complete engineer approval");
  bool wr=false; try{ await new ReadOnlyGuardedTransport(plc).ExchangeAsync(OmronHostLinkCodec.AddFcs("@00WD05760001"),TimeSpan.FromMilliseconds(50)); }catch(InvalidOperationException){wr=true;}
  Check(wr,"Safety: guarded transport throws on a write frame before it reaches the line");
  var (fr,rem,gb)=HostLink.SplitFrames("xx"+c1+"@00RD00"+c1);
  Check(fr.Count==2 && gb>=2,"HostLink: stream splitter drops garbage and truncated frame");
  // capture analysis (SYNTHETIC data built by the test, not a real capture)
  string wrf=OmronHostLinkCodec.AddFcs("@00WD05760001"); string Hx(string f)=>string.Join(" ",f.Select(ch=>((int)ch).ToString("X2")));
  string rsp=OmronHostLinkCodec.AddFcs("@00RD000007");
  string csv="# SYNTHETIC\n100,PC>PLC,"+Hx(c1)+"\n130,PLC>PC,"+Hx(rsp)+"\n200,PC>PLC,"+Hx(wrf);
  var rep=SerialCaptureParser.Parse("synthetic.csv",csv);
  Check(rep.Frames.Count==3 && rep.Commands.Count(c=>c.Frame.IsReadCommand)==1 && rep.NonReadCommands.Count()==1 && rep.Latencies().SequenceEqual(new[]{30.0}),"Capture: tap CSV decoded, write-like command flagged, latency measured");
  var pm="1\t0.00100000\tprobeton.exe\tIRP_MJ_WRITE\tSerial0\tLength "+c1.Length+": "+Hx(c1)+"\n2\t0.04000000\tprobeton.exe\tIRP_MJ_READ\tSerial0\tLength "+rsp.Length+": "+Hx(rsp)+"\n3\t0.0\tprobeton.exe\tIOCTL_SERIAL_SET_BAUD_RATE\tSerial0\tRate: 19200";
  var rep2=SerialCaptureParser.Parse("pm.log",pm);
  Check(rep2.Frames.Count==2 && rep2.SerialNotes.Any(n=>n.Contains("19200")) && rep2.ToMarkdown().Contains("RD") && rep2.ToGoldenJson().Contains("frames"),"Capture: Portmon log decoded, baud noted, report/golden export produced");
}
// ---------- recipe form / silo selection ----------
var f5=Path.Combine(Path.GetTempPath(),"propeton-rcp-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
  var st=new SqlitePlantStore(f5); st.Initialize();
  var rf=new RecipeForm(0,st.NextRecipeNumber(),"100","100",new decimal[]{755,320,470,350},new decimal[]{110,0,0,0},215,0,0);
  Check(rf.TotalKg==2220m,"Recipe: total of the XP photo recipe equals 2220 kg");
  Check(st.SaveRecipeForm(rf)==null && st.GetRecipeForms().Count==1 && st.GetRecipeForms()[0].TotalKg==2220m,"Recipe: save and reload round-trips");
  Check(st.SaveRecipeForm(rf with{Number=2})!=null,"Recipe: duplicate code is refused");
  Check(st.SaveRecipeForm(rf with{Id=0,Number=3,Code="X",WaterKg=-1})!=null && st.SaveRecipeForm(rf with{Id=0,Number=3,Code="X",Name=" "})!=null,"Recipe: negative weight and empty name are refused");
  var saved=st.GetRecipeForms()[0]; Check(st.SaveRecipeForm(saved with{WaterKg=200})==null && st.GetRecipeForms()[0].WaterKg==200m,"Recipe: update works");
  st.DeleteRecipeForm(saved.Id); Check(st.GetRecipeForms().Count==0,"Recipe: delete works");
  Check(st.GetSiloSlots().Count==4 && st.GetSiloSlots().All(x=>!x.Selected && x.Mode=="عادي"),"Silo: four silos, none selected by default");
  st.SelectSilo(3); Check(st.GetSiloSlots().Count(x=>x.Selected)==1 && st.GetSiloSlots()[2].Selected,"Silo: legacy single-select still clears the others (local only)");
  st.SetSiloSelected(1,true); st.SetSiloSelected(4,true);
  Check(st.GetSiloSlots().Where(x=>x.Selected).Select(x=>x.Silo).SequenceEqual(new[]{1,3,4}),"Silo: multiple cement silos can be selected together");
  st.SetSiloSelected(3,false); Check(st.GetSiloSlots().Where(x=>x.Selected).Select(x=>x.Silo).SequenceEqual(new[]{1,4}),"Silo: one selection can be disabled without clearing the others");
  var multiCement = new RecipeForm(0,2,"متعدد","MC",new decimal[4],new decimal[]{50,0,25,0},10,0,0);
  Check(CementSiloPolicy.Validate(multiCement,new HashSet<int>{1,3}) is null && CementSiloPolicy.Validate(multiCement,new HashSet<int>{1})?.Contains("سايلو 3")==true,"Silo: start policy requires every non-zero cement silo to be selected");
  bool oor=false; try{ st.SelectSilo(5);}catch(ArgumentOutOfRangeException){oor=true;} Check(oor,"Silo: out-of-range silo rejected");
} finally { try{File.Delete(f5);}catch{} }
// ---------- master data (قيد الدخول) ----------
var f6=Path.Combine(Path.GetTempPath(),"propeton-mst-"+Guid.NewGuid().ToString("N")+".sqlite");
try {
  var ms=new SqlitePlantStore(f6); ms.Initialize(); string? me;
  Dictionary<string,string> V(params (string,string)[] kv)=>kv.ToDictionary(x=>x.Item1,x=>x.Item2);
  Check(MasterCatalog.All.Count==8 && MasterCatalog.All.All(e=>e.Fields.Length>=3),"Master: eight legacy entities defined from the manual");
  Check(ms.SaveMaster("customer",null,V(("code","C1"),("name","")),out me)==null && me!=null,"Master: required name enforced");
  Check(ms.SaveMaster("customer",null,V(("code","C1"),("name","زبون")),out me)=="C1" && me==null,"Master: customer saved");
  Check(ms.SaveMaster("customer",null,V(("code","C1"),("name","آخر")),out me)==null && me!=null,"Master: duplicate code refused");
  Check(ms.SaveMaster("site",null,V(("code","S1"),("name","موقع"),("customer","NOPE")),out me)==null && me!=null,"Master: dangling reference refused");
  Check(ms.SaveMaster("site",null,V(("code","S1"),("name","موقع"),("customer","C1")),out me)=="S1","Master: site with valid customer saved");
  Check(ms.SaveMaster("driver",null,V(("code","D1"),("name","سائق"),("active","1")),out me)=="D1","Master: driver saved");
  Check(ms.SaveMaster("truck",null,V(("number","12345"),("capacity","7.5"),("active","1"),("driver","D1")),out me)=="1" && ms.SaveMaster("truck",null,V(("number","999"),("capacity","6")),out me)=="2","Master: auto-coded trucks get 1,2");
  Check(ms.SaveMaster("truck",null,V(("number","1"),("capacity","-3")),out me)==null && ms.SaveMaster("truck",null,V(("number","1"),("capacity","abc")),out me)==null,"Master: negative/non-numeric capacity refused");
  var o=ms.SaveMaster("order",null,V(("date","2026-11-07"),("customer","C1"),("site","S1"),("required_m3","30"),("delivered_m3","999"),("driver","D1")),out me);
  Check(o=="1" && ms.ListMaster("order")[0].Values["delivered_m3"]=="","Master: read-only delivered_m3 cannot be set by the user");
  Check(ms.SaveMaster("order",null,V(("date","07/11/2026"),("customer","C1"),("required_m3","1")),out me)==null,"Master: bad date format refused");
  Check(ms.DeleteMaster("customer","C1")!=null && ms.DeleteMaster("driver","D1")!=null && ms.DeleteMaster("site","S1")!=null,"Master: referenced records cannot be deleted");
  ms.DeleteMaster("order","1"); Check(ms.DeleteMaster("site","S1")==null && ms.ListMaster("site").Count==0,"Master: delete allowed once nothing references it");
  Check(ms.SaveMaster("material",null,V(("code","M1"),("name","سمنت"),("warn_qty","50")),out me)=="M1" && ms.SaveMaster("stock",null,V(("material","M1"),("qty","1000")),out me)=="1" && ms.DeleteMaster("material","M1")!=null,"Master: stock keeps its material");
  var rcp=new RecipeForm(0,1,"100","100",new decimal[]{1,1,1,1},new decimal[4],1,0,0); ms.SaveRecipeForm(rcp);
  ms.SaveRecipeForm(new RecipeForm(0,2,"y","Y2",new decimal[4],new decimal[4],1,0,0,2.5m)); Check(ms.GetRecipeForms().First(x=>x.Code=="Y2").YieldM3==2.5m && ms.GetRecipeForms().First(x=>x.Code=="100").YieldM3==0m,"Recipe: yield (METREKUP) round-trips through the database"); ms.DeleteRecipeForm(ms.GetRecipeForms().First(x=>x.Code=="Y2").Id);
  Check(ms.SaveMaster("order",null,V(("date","2026-11-07"),("customer","C1"),("recipe","100"),("required_m3","5")),out me)!=null && ms.DeleteRecipeForm(ms.GetRecipeForms()[0].Id)!=null,"Master: recipe used by an order cannot be deleted");
  Check(ms.Lookup("recipe").Count==1 && ms.Lookup("customer").Count==1,"Master: lookups for reference fields");
} finally { SqliteConnection.ClearAllPools(); try{File.Delete(f6);}catch{} }
// ---- full backup / verify / staged restore ----
{
  string bd=Path.Combine(Path.GetTempPath(),"pn-bk-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(bd);
  string bdb=Path.Combine(bd,"propeton.sqlite"), bdir=Path.Combine(bd,"backups"), bext=Path.Combine(bd,"external");
  try
  {
    var bs=new SqlitePlantStore(bdb); bs.Initialize();
    bs.SaveRecipeForm(new RecipeForm(0,1,"A","A1",new decimal[]{100,0,0,0},new decimal[]{50,0,0,0},20,0,0));
    File.WriteAllText(Path.Combine(bd,"recovery_pending.json"),"{\"x\":1}");
    var br=BackupService.CreateFull(bs,bdir,5,"manual",bext,"t");
    var bm=BackupService.ReadManifest(br.File);
    Check(br.File.EndsWith(".zip") && File.Exists(br.File) && br.ExtraCopy is not null && File.Exists(br.ExtraCopy) && bm is { Reason:"manual", SchemaVersion: >0 } && bm.Rows["recipe_forms"]==1 && bm.Extra.Contains("recovery_pending.json"),"Backup: full zip with manifest, row counts, recovery file and external copy");
    Check(BackupService.Verify(br.File).Ok && BackupService.Verify(br.ExtraCopy!).Ok,"Backup: verification passes (SHA-256 + integrity_check)");
    string bad=Path.Combine(bdir,"propeton-19990101-000000-manual.zip"); File.Copy(br.File,bad,true);
    using(var z=System.IO.Compression.ZipFile.Open(bad,System.IO.Compression.ZipArchiveMode.Update)){ var e=z.GetEntry("propeton.sqlite")!; byte[] buf; using(var st=e.Open()){ using var ms2=new MemoryStream(); st.CopyTo(ms2); buf=ms2.ToArray(); } e.Delete(); buf[buf.Length/2]^=0xFF; var ne=z.CreateEntry("propeton.sqlite"); using var w=ne.Open(); w.Write(buf,0,buf.Length); }
    Check(!BackupService.Verify(bad).Ok,"Backup: a tampered archive is rejected");
    Check(BackupService.Verify(Path.Combine(bdir,"nope.zip")).Ok==false,"Backup: missing file is rejected");
    bs.SaveRecipeForm(new RecipeForm(0,2,"B","B2",new decimal[4],new decimal[4],1,0,0));
    Check(bs.GetRecipeForms().Count==2,"Backup: live DB changed after the backup");
    BackupService.StageRestore(br.File,bdb); Check(BackupService.HasPendingRestore(bdb) && bs.GetRecipeForms().Count==2,"Backup: staging does not touch the live database");
    SqliteConnection.ClearAllPools();
    File.Delete(Path.Combine(bd,"recovery_pending.json"));
    var note=BackupService.ApplyPendingRestore(bdb);
    var bs2=new SqlitePlantStore(bdb); bs2.Initialize();
    Check(note is not null && note.StartsWith("تمت") && bs2.GetRecipeForms().Count==1 && bs2.GetRecipeForms()[0].Code=="A1" && File.Exists(Path.Combine(bd,"recovery_pending.json")) && !BackupService.HasPendingRestore(bdb) && BackupService.List(bdir).Any(x=>x.Path.Contains("before-restore-replaced")),"Backup: restore applied at start, old database kept aside, recovery file restored");
    for(int i=0;i<4;i++){ System.Threading.Thread.Sleep(1100); BackupService.CreateFull(bs2,bdir,3,"auto",null,"t"); }
    Check(BackupService.List(bdir).Count(x=>!x.Path.Contains("before-restore"))<=3 && BackupService.LatestAgeDays(bdir)==0,"Backup: retention keeps only the newest N; latest age is 0 days");
  } finally { SqliteConnection.ClearAllPools(); try{Directory.Delete(bd,true);}catch{} }
}

// ---- users / permissions / m3 reports / PLC error translation ----
{
    var ufile=Path.Combine(Path.GetTempPath(),"propeton-users-"+Guid.NewGuid().ToString("N")+".sqlite");
    var us=new SqlitePlantStore(ufile); us.Initialize(); var svc=new UserService(us);
    Check(svc.Count==0,"Users: a fresh database has no accounts (no default user)");
    Check(PasswordHasher.Verify("abc123",PasswordHasher.Hash("abc123")) && !PasswordHasher.Verify("abc124",PasswordHasher.Hash("abc123")),"Users: PBKDF2 hash verifies only the right password");
    Check(PasswordHasher.Hash("x1y2z3")!=PasswordHasher.Hash("x1y2z3"),"Users: salts differ per hash");
    Check(svc.Create("admin","","Pass1234",true,true,Array.Empty<string>(),"t") is null,"Users: first admin created");
    Check(svc.Create("ADMIN","","Pass1234",false,false,Array.Empty<string>(),"t")!=null,"Users: duplicate name rejected (case-insensitive)");
    Check(svc.Create("a b","","Pass1234",false,false,Array.Empty<string>(),"t")!=null && svc.Create("bad","","123",false,false,Array.Empty<string>(),"t")!=null,"Users: invalid name/password rejected");
    Check(svc.Create("op1","Operator","Zx9mqw12",false,false,new[]{"production","report"},"admin") is null,"Users: operator created with page list");
    var op=svc.Authenticate("op1","Zx9mqw12").User;
    Check(op!=null && !op.IsAdmin && op.Pages.SetEquals(new[]{"production","report"}),"Users: sign-in returns the saved page list");
    Check(svc.Authenticate("op1","wrong").User==null && svc.Authenticate("nobody","x").User==null,"Users: wrong password / unknown user rejected");
    var t0=DateTimeOffset.Now; string? lastErr=null; for(int i=0;i<UserService.MaxFailures;i++) lastErr=svc.Authenticate("op1","bad"+i,t0).Error;
    Check(svc.Authenticate("op1","Zx9mqw12",t0.AddSeconds(10)).User==null && svc.Authenticate("op1","Zx9mqw12",t0.AddMinutes(3)).User!=null,"Users: lock-out after repeated failures, released after the lock time");
    var adm=svc.List().First(u=>u.Username=="admin"); var opu=svc.List().First(u=>u.Username=="op1");
    Check(svc.Update(adm.Id,"",false,true,true,Array.Empty<string>(),"admin")!=null && svc.Delete(adm.Id,"other")!=null,"Users: last admin cannot be demoted or deleted");
    Check(svc.Update(opu.Id,"Operator",false,false,false,Array.Empty<string>(),"admin") is null && svc.Authenticate("op1","Zx9mqw12",t0.AddMinutes(9)).User==null,"Users: disabled account cannot sign in");
    Check(svc.ResetPassword(opu.Id,"newPass9","admin") is null && svc.Update(opu.Id,"Operator",false,true,false,new[]{"production"},"admin") is null && svc.Authenticate("op1","newPass9",t0.AddMinutes(10)).User!=null,"Users: password reset works");
    Check(svc.ChangeOwnPassword("op1","bad","zzzz9999")!=null && svc.ChangeOwnPassword("op1","newPass9","zzzz9999") is null,"Users: own password change needs the old password");
    Check(svc.EmergencyReset("admin","Recover77") is null && svc.Authenticate("admin","Recover77",t0.AddMinutes(20)).User!=null,"Users: emergency admin reset");
    var evs=svc.Events(500).Select(e=>e.Event).ToHashSet();
    Check(evs.Contains("LOGIN_OK") && evs.Contains("LOGIN_FAILED") && evs.Contains("ACCOUNT_LOCKED") && evs.Contains("PASSWORD_CHANGED") && evs.Contains("EMERGENCY_PASSWORD_RESET"),"Users: sign-in/audit events are logged");

    ConsumptionRecord C(string day,string st,decimal m3)=>new(0,null,1,DateTimeOffset.Parse(day+"T10:00:00+00:00"),null,st,"R",m3,"","","","","",1,Array.Empty<ConsumptionItem>());
    var recs=new[]{C("2026-01-05","COMPLETE",3m),C("2026-01-05","COMPLETE",2.5m),C("2026-01-20","INCOMPLETE",3m),C("2026-02-03","COMPLETE_PANEL",1m),C("2027-01-02","COMPLETE",3m)};
    var day=ReportService.PouredVolume(recs,GroupBy.Day); var mon=ReportService.PouredVolume(recs,GroupBy.Month); var yr=ReportService.PouredVolume(recs,GroupBy.Year);
    Check(day.Rows.Count>=4 && mon.Rows.Count==3 && yr.Rows.Count==2,"Reports m3: day/month/year grouping");
    Check(yr.Totals![2]=="9.50","Reports m3: only COMPLETE batches are summed (3+2.5+1+3=9.5, incomplete excluded)");
    Check(yr.Rows.Sum(r=>int.Parse(r[3]))==1,"Reports m3: incomplete batches are counted separately");
    var at=DateTimeOffset.Parse("2026-03-01T10:00:00+00:00");
    ConsumptionRecord B(int no,int from,int to)=>new(no,7,no,at.AddSeconds(from),at.AddSeconds(to),"COMPLETE","R",2m,"","","","","",1,Array.Empty<ConsumptionItem>());
    var pour=ReportService.MergeByPour(new[]{B(1,0,85),B(2,100,177)});
    var prodT=ReportService.Production(pour);
    Check(prodT.Rows[0][11]=="02:57" && prodT.Rows[0][12].Contains("1: 01:25") && prodT.Rows[0][12].Contains("2: 01:17") && prodT.Totals![11]=="02:57" && prodT.Headers.Length==prodT.Totals.Length && prodT.Headers.Length==prodT.Rows[0].Length,"Reports time: pour total is first start to last end, each batch listed");
    Check(ReportService.Dur(3725)=="1:02:05","Reports time: hours format");

    // ---- hand-computed: an order of 5 x 2 m3 whose last batch stopped half way ----
    ConsumptionRecord P(int no,string st,decimal actual)=>new(no,7,no,at.AddMinutes(no*5),at.AddMinutes(no*5+3),st,"R",2m,"","","","","",1,new[]{new ConsumptionItem("AGG","ركام 1",1000m,actual)});
    var five=ReportService.MergeByPour(new[]{P(1,"COMPLETE",1010),P(2,"COMPLETE",990),P(3,"COMPLETE",1000),P(4,"COMPLETE",1005),P(5,"INCOMPLETE",400)});
    var pv=ReportService.PouredVolume(five,GroupBy.Day);
    Check(pv.Totals![1]=="4" && pv.Totals![2]=="8.00" && pv.Totals![3]=="1","Calc: 4 finished batches of a stopped order count as 8 m3 (got "+pv.Totals![1]+" / "+pv.Totals![2]+" / "+pv.Totals![3]+")");
    var tot=ReportService.ProductionTotals(five,GroupBy.Day);
    Check(tot.Totals![1]=="5" && tot.Totals![2]=="8.00" && ReportService.MaterialTotals(five).Rows[0][1]=="5","Calc: the batches column counts batches, not orders (got "+tot.Totals![1]+" / "+tot.Totals![2]+")");
    var panel=new ConsumptionRecord(9,null,1,at,at.AddMinutes(1),"COMPLETE_PANEL","",0m,"","","","","",1,new[]{new ConsumptionItem("AGG","ركام 1",null,700m)});
    var mixed=ReportService.MaterialTotals(new[]{P(1,"COMPLETE",1010),panel}).Rows[0];
    Check(mixed[2]=="1,000.0" && mixed[3]=="1,710.0" && mixed[4]=="10.0" && mixed[5]=="1.0%" && mixed.Length>6 && mixed[6]=="700.0","Calc: a panel batch with no required weight is not an excess ("+string.Join(" | ",mixed)+")");
    var slip=ReportService.BatchSlip(P(1,"COMPLETE",1010));
    Check(slip.Totals![3]=="10.0" && slip.Totals![4]=="1.0%","Calc: the slip totals its difference ("+string.Join(" | ",slip.Totals!)+")");
    Check(PlcErrorTranslator.ForEndCode("0B").Cause.Length>0 && PlcErrorTranslator.ForEndCode("13").Fix.Length>0,"PLC errors: end codes translated to Arabic cause + fix");
    Check(PlcErrorTranslator.Short("TimeoutException: timed out").Any(c=>c>='\u0600' && c<='\u06FF'),"PLC errors: timeout text is Arabic");
    try{File.Delete(ufile);}catch{}
}
await CommandTests.RunAsync((ok,d)=>Check(ok,d),cat);
await EquipmentTestsCheck.RunAsync((ok,d)=>Check(ok,d),cat);
await LiveLinkTests.RunAsync((ok,d)=>Check(ok,d),cat);
// ---------- cement silo ledger ----------
{
 var cdb=Path.Combine(Path.GetTempPath(),"propeton-cement-"+Guid.NewGuid().ToString("N")+".sqlite");
 try {
  var cs=new SqlitePlantStore(cdb); cs.Initialize();
  cs.SetCementLedgerStart(new DateTime(2026,11,1)); cs.SetCementOpening(new decimal[]{10000,0,0,0});
  cs.AddCementPurchase(new DateTime(2026,11,2),"A-1","مورد","",new decimal[]{20000,15000,0,0}); // one invoice split over silo 1 and 2
  cs.AddCementPurchase(new DateTime(2026,10,20),"OLD","","",new decimal[]{0,0,0,99000});       // before ledger start => ignored
  var rec=new ConsumptionRecord(0,null,1,new DateTimeOffset(2026,11,3,9,0,0,TimeSpan.Zero),null,"COMPLETE","R",1m,"","","","","",1,
    new List<ConsumptionItem>{ new("CEM","سمنت 1",null,12000m), new("CEM","سمنت 2",null,20000m), new("AGG","ركام 1",null,500m) });
  cs.SaveConsumption(rec);
  var bal=cs.GetCementBalances();
  Check(bal[0].BalanceKg==18000m,"Silo1 balance = 10t opening + 20t bought - 12t poured");
  Check(bal[1].BalanceKg==-5000m,"Silo2 balance goes negative when more is poured than bought (-5t)");
  Check(bal[3].BalanceKg==0m,"Invoice dated before the ledger start is ignored");
  Check(CementStock.Validate("x",new decimal[]{0,0,0,0})!=null && CementStock.Validate("x",new decimal[]{1,0,0,0})==null,"Cement invoice validation");
  var pl=cs.ListCementPurchases(); cs.DeleteCementPurchase(pl.First(x=>x.DocNo=="A-1").Id);
  Check(cs.GetCementBalances()[0].BalanceKg==-2000m,"Deleting an invoice lowers the balance");
 } finally { SqliteConnectionCleanup(cdb); }
}
// ---- v0.8.0: tamper evidence / audit chain / recovery token / password policy / scale kinds ----
{
    string NewDb() => Path.Combine(Path.GetTempPath(), "propeton-integ-" + Guid.NewGuid().ToString("N") + ".sqlite");
    int Raw(string path, string sql) { using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString); c.Open(); using var q = c.CreateCommand(); q.CommandText = sql; return q.ExecuteNonQuery(); }
    // A: authorization written straight into the file (no API) is not honoured
    var pa = NewDb(); var sa = new SqlitePlantStore(pa); sa.Initialize();
    Raw(pa, "UPDATE controllers SET commissioning_status='COMMISSIONED' WHERE id=1");
    Check(!sa.IsControllerAuthorized(), "Integrity: COMMISSIONED set directly in the file is NOT accepted");
    // B: legitimate authorization is accepted, then edited behind the program's back
    var pb = NewDb(); var sb2 = new SqlitePlantStore(pb); sb2.Initialize(); sb2.AuthorizeController("eng", "", "unit");
    Check(sb2.IsControllerAuthorized(), "Integrity: authorization through the API is accepted");
    Raw(pb, "UPDATE controllers SET ladder_checksum='deadbeef' WHERE id=1");
    Check(!sb2.IsControllerAuthorized(), "Integrity: editing the controller row after authorization breaks the seal");
    // C: settings edited directly
    var pc = NewDb(); var sc = new SqlitePlantStore(pc); sc.Initialize(); sc.AuthorizeController("eng", "", "unit"); sc.SaveSetting("test.key", null, "1", "t", "SET");
    Check(sc.IsControllerAuthorized(), "Integrity: settings saved through the API keep the seal valid");
    Raw(pc, "UPDATE app_settings SET value='tampered' WHERE key='test.key'");
    Check(!sc.IsControllerAuthorized(), "Integrity: editing a setting directly disables live control");
    // C2: power cut between writing the row and writing its seal must leave BOTH or NEITHER
    {
        var p = NewDb(); var s = new SqlitePlantStore(p); s.Initialize(); s.AuthorizeController("eng", "", "unit"); var u = new UserService(s);
        u.Create("boss", "", "Qw7rtz91", true, true, Array.Empty<string>(), "t");
        Raw(p, "CREATE TRIGGER cut BEFORE UPDATE ON integrity_seals WHEN NEW.name IN ('settings','users','controller') BEGIN SELECT RAISE(ABORT,'power cut'); END");
        void Cut(Action a) { try { a(); } catch (SqliteException) { } }
        Cut(() => s.SaveSetting("test.key", null, "1", "t", "SET"));
        Cut(() => u.Create("opx", "", "Zx9mqw12", false, false, Array.Empty<string>(), "boss"));
        Cut(() => s.RevokeControllerAuthorization("eng"));
        Raw(p, "DROP TRIGGER cut");
        Check(s.IsControllerAuthorized() && !s.UsersTampered, "Integrity: an interrupted save does not look like tampering [" + string.Join(" | ", s.IntegrityProblems()) + "]");
    }
    // C3: an unconfirmed start is never resent unless the site switches that protection off
    { var s = new SqlitePlantStore(NewDb()); s.Initialize(); Check(new SettingsService(s).GetBool("safety.lock_unresolved_start"), "Settings: the unresolved-start lock is on by default"); }
    // D: users edited directly; recovery re-seals
    var pd = NewDb(); var sd = new SqlitePlantStore(pd); sd.Initialize(); var ud = new UserService(sd);
    Check(ud.Create("boss", "", "Qw7rtz91", true, true, Array.Empty<string>(), "t") is null && ud.Create("opx", "", "Zx9mqw12", false, false, Array.Empty<string>(), "boss") is null, "Integrity: users created through the sealed path");
    Check(!sd.UsersTampered && sd.VerifyChain().Ok && sd.IntegrityProblems().Count == 0, "Integrity: untouched database is clean (seals + chain)");
    Raw(pd, "UPDATE app_users SET is_admin=1 WHERE username='opx'");
    Check(sd.UsersTampered && ud.Authenticate("boss", "Qw7rtz91").User == null && sd.IntegrityProblems().Count > 0, "Integrity: privilege escalation in app_users blocks sign-in and is reported");
    // E: recovery token
    using var ec = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    var priv = Convert.ToBase64String(ec.ExportPkcs8PrivateKey()); var pub = Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo());
    using var ec2 = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256); var pub2 = Convert.ToBase64String(ec2.ExportSubjectPublicKeyInfo());
    var now = DateTimeOffset.UtcNow; const string mach = "AAAA-BBBB-CCCC-DDDD";
    var tok = RecoveryToken.Issue(priv, "boss", mach, TimeSpan.FromHours(2), now);
    var ok = RecoveryToken.Verify(tok, mach, now, pub);
    Check(ok.Claims is { User: "boss" } && ok.Error is null, "Recovery: valid token accepted");
    Check(RecoveryToken.Verify(tok, "1111-2222-3333-4444", now, pub).Claims is null, "Recovery: token for another machine rejected");
    Check(RecoveryToken.Verify(tok, mach, now.AddHours(3), pub).Claims is null, "Recovery: expired token rejected");
    Check(RecoveryToken.Verify(tok, mach, now, pub2).Claims is null, "Recovery: token signed by another key rejected");
    // E2: machine-bound yearly licence (same crypto; the gate stores it and uses a monotonic clock so the PC clock cannot be turned back to dodge expiry)
    {
        var dir = Path.Combine(Path.GetTempPath(), "pn_lic_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var gate = new LicenseGate(dir, pub);                       // pub = the test key; real app uses the compiled-in licence key
        var me = gate.MachineId;                                    // this machine's real id
        Check(gate.Evaluate(now).State == LicenseState.NeedsActivation, "Licence: a fresh install needs activation");
        var good = LicenseToken.Issue(priv, me, TimeSpan.FromDays(365), now);
        Check(gate.Activate(good, now).Ok && gate.Evaluate(now).Ok, "Licence: a code issued for this machine activates and runs");
        var other = LicenseToken.Issue(priv, "9999-8888-7777-6666", TimeSpan.FromDays(365), now);
        Check(gate.Activate(other, now).State == LicenseState.WrongMachine && gate.Evaluate(now).Ok, "Licence: a code for another machine is refused and does not replace the valid one");
        var forged = LicenseToken.Issue(Convert.ToBase64String(ec2.ExportPkcs8PrivateKey()), me, TimeSpan.FromDays(365), now);
        Check(gate.Activate(forged, now).State == LicenseState.NeedsActivation, "Licence: a code signed by another key is rejected");
        // clock rolled FORWARD past expiry then the licence read again -> expired, and rolling the clock back cannot revive it
        var dir2 = Path.Combine(Path.GetTempPath(), "pn_lic2_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir2);
        var g2 = new LicenseGate(dir2, pub);
        var short1 = LicenseToken.Issue(priv, g2.MachineId, TimeSpan.FromDays(2), now);
        Check(g2.Activate(short1, now).Ok, "Licence: short code activates");
        Check(g2.Evaluate(now.AddDays(10)).State == LicenseState.Expired, "Licence: past the expiry it locks again (re-activation needed)");
        Check(g2.Evaluate(now).State == LicenseState.Expired, "Licence: once a later date was seen, turning the clock back does not revive the expired licence");
        // E3: the signing key can be stored password-encrypted (what the Activate tool reads) and never decrypts with the wrong password
        {
            var plainKey = priv; var pwd = "Taharoding1@";
            var enc = EncryptedKey.Encrypt(plainKey, pwd);
            Check(EncryptedKey.LooksEncrypted(enc) && !EncryptedKey.LooksEncrypted(plainKey), "KeyVault: an encrypted blob is recognisable and a plain key is not");
            Check(EncryptedKey.Decrypt(enc, pwd) == plainKey, "KeyVault: the right password returns the exact signing key");
            Check(EncryptedKey.Decrypt(enc, "wrong") is null && EncryptedKey.Decrypt(enc, pwd + " ") is null, "KeyVault: a wrong password returns nothing (no partial key leak)");
            var bytes = Convert.FromBase64String(enc); bytes[^1] ^= 0xFF; Check(EncryptedKey.Decrypt(Convert.ToBase64String(bytes), pwd) is null, "KeyVault: a tampered blob is rejected (AES-GCM tag)");
            // the decrypted key still issues codes the shipped app accepts (end-to-end through the test public key)
            var code = LicenseToken.Issue(EncryptedKey.Decrypt(enc, pwd)!, g2.MachineId, TimeSpan.FromDays(30), now);
            Check(new LicenseGate(Path.Combine(Path.GetTempPath(), "pn_lic3_" + Guid.NewGuid().ToString("N")), pub).Activate(code, now).Ok, "KeyVault: a code signed by the decrypted key activates");
        }
        try { Directory.Delete(dir, true); Directory.Delete(dir2, true); } catch (IOException) { }
    }
    var bad = tok.Substring(0, tok.Length - 3) + (tok.EndsWith("AAA") ? "BBB" : "AAA");
    Check(RecoveryToken.Verify(bad, mach, now, pub).Claims is null, "Recovery: altered signature rejected");
    var nonce = ok.Claims!.Nonce;
    Check(ud.RecoverAdmin("boss", "NewPass55x", nonce) is null && !sd.UsersTampered && ud.Authenticate("boss", "NewPass55x").User != null, "Recovery: valid token resets the admin and re-seals the users");
    Check(ud.RecoverAdmin("boss", "Another77y", nonce) != null, "Recovery: the same token cannot be used twice");
    // F: audit chain
    var pf = NewDb(); var sf = new SqlitePlantStore(pf); sf.Initialize(); var uf = new UserService(sf);
    uf.Create("boss", "", "Qw7rtz91", true, true, Array.Empty<string>(), "t"); uf.Create("opx", "", "Zx9mqw12", false, false, Array.Empty<string>(), "boss"); uf.Create("opy", "", "Zx9mqw13", false, false, Array.Empty<string>(), "boss");
    Check(sf.VerifyChain().Ok, "Chain: intact chain verifies");
    Raw(pf, "UPDATE audit_chain SET payload='x' WHERE id=(SELECT MIN(id)+1 FROM audit_chain)");
    Check(!sf.VerifyChain().Ok, "Chain: editing a past entry is detected");
    var pg = NewDb(); var sg = new SqlitePlantStore(pg); sg.Initialize(); var ug = new UserService(sg);
    ug.Create("boss", "", "Qw7rtz91", true, true, Array.Empty<string>(), "t"); ug.Create("opx", "", "Zx9mqw12", false, false, Array.Empty<string>(), "boss"); ug.Create("opy", "", "Zx9mqw13", false, false, Array.Empty<string>(), "boss");
    Raw(pg, "DELETE FROM audit_chain WHERE id=(SELECT MIN(id)+1 FROM audit_chain)");
    Check(!sg.VerifyChain().Ok, "Chain: deleting a middle entry is detected");
    // G: password policy
    Check(UserService.ValidatePassword("short1") != null && UserService.ValidatePassword("aaaaaaaa") != null && UserService.ValidatePassword("12345678") != null && UserService.ValidatePassword("password1") != null && UserService.ValidatePassword("myboss123", "boss") != null && UserService.ValidatePassword("Zx9mqw12", "boss") == null, "Policy: weak / common / username-containing passwords rejected, a sound one accepted");
    // H: scale kinds by real tag prefixes
    Check(WeightScale.KindOf("CMLCR") == WeightKind.Cement && WeightScale.KindOf("DARACM") == WeightKind.Cement && WeightScale.KindOf("SULCR") == WeightKind.Water && WeightScale.KindOf("KTLCR") == WeightKind.Additive && WeightScale.KindOf("AG1LCR") == WeightKind.Aggregate, "Scale: KindOf is prefix based (CM/SU/KT, DARA prefix stripped, else aggregate)");
// ---- v0.9: maintenance log, runtime counters, stock forecast ----
{
    var mf = Path.Combine(Path.GetTempPath(), "propeton-maint-" + Guid.NewGuid().ToString("N") + ".sqlite");
    try
    {
        var ms = new SqlitePlantStore(mf); ms.Initialize();
        var eq = ms.ListEquipment(); var mixer = eq.First(e => e.Code == "MIXER");
        Check(eq.Count >= 10 && mixer.RuntimeSource == "BATCH" && eq.First(e => e.Code == "WBELT").RuntimeBits.Contains("QWB1ST"), "Maint: default equipment seeded with runtime sources");
        Check(ms.ListPlans().Count >= 10, "Maint: default recurring plans seeded");
        Check(ms.GetPlanStatuses(DateTime.Today).All(x => x.State == DueState.Ok), "Maint: fresh plans are not due");
        var lubePlan = ms.ListPlans().First(p => p.EquipmentId == mixer.Id && p.Kind == MaintKind.Lubrication);
        Check(ms.GetPlanStatuses(DateTime.Today.AddDays((lubePlan.EveryDays ?? 3) + 2)).First(x => x.Plan.Id == lubePlan.Id).State == DueState.Overdue, "Maint: plan becomes overdue after its interval");
        var okIn = new MaintEventInput(mixer.Id, MaintKind.Repair, DateTime.Now, "Ali", "replaced oil seal", "", "", 30, null, new[] { new MaintPart("oil seal", "S-100", 2, "pcs", "") });
        int evId = ms.AddMaintEvent(okIn, "admin");
        var evs = ms.ListMaintEvents(mixer.Id);
        Check(evs.Count == 1 && evs[0].Parts.Count == 1 && evs[0].Parts[0].Qty == 2 && evs[0].Technician == "Ali" && evs[0].DowntimeMin == 30, "Maint: service with replaced part is stored and read back");
        ms.AddMaintEvent(new MaintEventInput(mixer.Id, MaintKind.Lubrication, DateTime.Now, "Ali", "", "EP2", "main bearing", 0, lubePlan.Id, Array.Empty<MaintPart>()), "admin");
        Check(ms.GetPlanStatuses(DateTime.Today.AddDays(1)).First(x => x.Plan.Id == lubePlan.Id).State == DueState.Ok, "Maint: logging the task resets its plan");
        bool editBlocked = false, deleteBlocked = false;
        using (var c = new SqliteConnection("Data Source=" + mf))
        {
            c.Open();
            try { using var q = c.CreateCommand(); q.CommandText = "UPDATE maint_events SET description='x' WHERE id=" + evId; q.ExecuteNonQuery(); } catch (SqliteException) { editBlocked = true; }
            try { using var q = c.CreateCommand(); q.CommandText = "DELETE FROM maint_events WHERE id=" + evId; q.ExecuteNonQuery(); } catch (SqliteException) { deleteBlocked = true; }
        }
        Check(editBlocked && deleteBlocked, "Maint: a logged service cannot be edited or deleted in the database");
        ms.VoidMaintEvent(evId, "wrong machine", "admin");
        Check(ms.ListMaintEvents(mixer.Id).First(x => x.Id == evId) is { Voided: true, VoidReason: "wrong machine" } && ms.ListMaintEvents(mixer.Id, includeVoided: false).All(x => x.Id != evId), "Maint: voiding keeps the row but hides it from active views");
        Check(MaintenanceRules.Validate(okIn with { Technician = " " }, DateTime.Now) != null
            && MaintenanceRules.Validate(okIn with { Parts = Array.Empty<MaintPart>(), Kind = MaintKind.PartReplacement }, DateTime.Now) != null
            && MaintenanceRules.Validate(okIn with { PerformedAt = DateTime.Now.AddDays(2) }, DateTime.Now) != null
            && MaintenanceRules.Validate(okIn with { Description = "" }, DateTime.Now) != null
            && MaintenanceRules.Validate(okIn, DateTime.Now) == null, "Maint: validation rejects missing technician/part/description and future dates");
        Check(MaintenanceRules.ValidateEquipment("MIX_2", "x", "BITS:QWB1ST") == null && MaintenanceRules.ValidateEquipment("bad code", "x", "NONE") != null && MaintenanceRules.ValidateEquipment("OK1", "x", "BITS:a b") != null, "Maint: equipment code and runtime source are validated");
        var tr = new Propeton.Infrastructure.Maintenance.RuntimeTracker(ms); var t0 = DateTime.UtcNow; IReadOnlySet<string> lit = new HashSet<string> { "QWB1ST" };
        for (int i = 0; i <= 120; i++) tr.Tick(lit, true, t0.AddSeconds(i * 5));          // 600 s with the belt on
        tr.Tick(lit, true, t0.AddSeconds(600 + 500));                                      // a long gap must not be counted
        tr.Tick(lit, false, t0.AddSeconds(1110)); tr.Tick(new HashSet<string>(), true, t0.AddSeconds(1115)); tr.Flush();
        var wb = ms.ListEquipment().First(e => e.Code == "WBELT"); var hrs = ms.GetUsages(new[] { wb })[wb.Id].Hours;
        Check(Math.Abs((double)hrs - 600.0 / 3600) < 0.002, "Maint: runtime counter counts on-time only (" + hrs + " h for 600 s; gaps/disconnects ignored)");
        Check(MaintenanceRules.Alarms(ms.GetPlanStatuses(DateTime.Today.AddDays(400))).Count > 0 && MaintenanceRules.Alarms(ms.GetPlanStatuses(DateTime.Today)).Count == 0, "Maint: only overdue plans raise notifications");
        ms.AddEquipment("PUMP9", "Test pump", "x", "NONE", "admin");
        bool dup = false; try { ms.AddEquipment("PUMP9", "Again", "x", "NONE", "admin"); } catch (ArgumentException) { dup = true; }
        Check(dup && ms.VerifyChain().Ok, "Maint: duplicate equipment code refused; audit chain still verifies");
    }
    finally { SqliteConnectionCleanup(mf); }

    var bal = new[] { new SiloBalance(1, 0, 10000, 5000), new SiloBalance(2, 0, 0, 0), new SiloBalance(3, 1000, 0, 0), new SiloBalance(4, 0, 4000, 4500) };
    var fc = StockForecast.Compute(bal, new decimal[] { 1000, 0, 800, 500 });
    Check(fc[0].BatchesLeft == 5 && fc[1].BatchesLeft is null && !fc[1].InUse && fc[2].BatchesLeft == 1 && fc[3].BatchesLeft == 0, "Stock: batches left = balance / average per batch");
    var al = StockForecast.Alarms(fc, 5, 0);
    Check(al.Select(a => a.Code).OrderBy(x => x).SequenceEqual(new[] { "STOCK_LOW_1", "STOCK_LOW_3", "STOCK_LOW_4" }) && StockForecast.Alarms(fc, 0, 0).Count == 1, "Stock: low-stock alarms per silo, unused silo ignored, threshold 0 keeps only empty");
    // ---- read-only status API ----
    {
        const string apiTok = "0123456789abcdef0123456789abcdef0123456789abcdef";
        Func<string, string, Propeton.Infrastructure.Api.ApiResponse?> routes = (p, q) => p == "/api/v1/status" ? new(200, "application/json", "{\"x\":1}") : p == "/m" ? new(200, "text/html", "<html/>") : null;
        string Req(string line, string extra = "") => line + "\r\nHost: x\r\n" + extra + "\r\n";
        int S(string line, string extra = "") => Propeton.Infrastructure.Api.StatusApiServer.Dispatch(Req(line, extra), apiTok, routes).Status;
        Check(S("GET /api/v1/status HTTP/1.1") == 401, "API: no token -> 401");
        Check(S("GET /api/v1/status?key=wrong HTTP/1.1") == 401 && S("GET /api/v1/status HTTP/1.1", "Authorization: Bearer nope\r\n") == 401, "API: wrong token -> 401");
        Check(S("GET /api/v1/status?key=" + apiTok + " HTTP/1.1") == 200 && S("GET /api/v1/status HTTP/1.1", "Authorization: Bearer " + apiTok + "\r\n") == 200, "API: right token (query or Bearer) -> 200");
        foreach (var m in new[] { "POST", "PUT", "DELETE", "PATCH" }) Check(S(m + " /api/v1/status?key=" + apiTok + " HTTP/1.1") == 405, "API: " + m + " refused (read only)");
        Check(S("GET /api/v1/write?key=" + apiTok + " HTTP/1.1") == 404 && S("GET /nothing?key=" + apiTok + " HTTP/1.1") == 404, "API: unknown path -> 404, no write route");
        Check(S("GET /health HTTP/1.1") == 200 && S("GET /m HTTP/1.1") == 200, "API: /health and /m are public and carry no data");
        Check(S("GET /" + new string('a', 2000) + " HTTP/1.1") == 400 && S("garbage") == 400, "API: oversize target and malformed request -> 400");
        Check(Propeton.Infrastructure.Api.StatusApiServer.Dispatch(Req("GET /api/v1/status HTTP/1.1"), "", routes).Status == 401, "API: empty server token never authorizes");
        var tp = Path.Combine(Path.GetTempPath(), "propeton-api-" + Guid.NewGuid().ToString("N") + ".token");
        try { var a = Propeton.Infrastructure.Api.ApiToken.LoadOrCreate(tp); var b = Propeton.Infrastructure.Api.ApiToken.LoadOrCreate(tp); var c = Propeton.Infrastructure.Api.ApiToken.Regenerate(tp); Check(a.Length >= 32 && a == b && c != a, "API: token is stable until regenerated"); } finally { try { File.Delete(tp); } catch { } }
        int port; { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        using var srv = new Propeton.Infrastructure.Api.StatusApiServer(routes, () => apiTok); srv.Start(port, false);
        using var http = new HttpClient();
        var apiOk = http.GetAsync($"http://127.0.0.1:{port}/api/v1/status?key={apiTok}").GetAwaiter().GetResult(); var no = http.GetAsync($"http://127.0.0.1:{port}/api/v1/status").GetAwaiter().GetResult();
        var post = http.PostAsync($"http://127.0.0.1:{port}/api/v1/status?key={apiTok}", new StringContent("{}")).GetAwaiter().GetResult();
        Check((int)apiOk.StatusCode == 200 && apiOk.Content.ReadAsStringAsync().GetAwaiter().GetResult() == "{\"x\":1}" && (int)no.StatusCode == 401 && (int)post.StatusCode == 405, "API: real socket round trip (200 / 401 / 405)");
        Check(!apiOk.Headers.Contains("Access-Control-Allow-Origin"), "API: no CORS header");
    }
}

}
// ---- silo selection is cached for the screen but never stale ----
{
 var path=Path.Combine(Path.GetTempPath(),"silo-cache-"+Guid.NewGuid().ToString("N")+".sqlite"); var st=new SqlitePlantStore(path); st.Initialize();
 for(int i=1;i<=4;i++) st.SetSiloSelected(i,i==1);
 var a=st.GetSiloSlots(); Check(ReferenceEquals(a,st.GetSiloSlots()),"Silo slots: the second read does not go to the database");
 st.SetSiloSelected(3,true); Check(st.GetSiloSlots().Single(x=>x.Silo==3).Selected,"Silo slots: a change is seen at once");
}
// ---- one active notification per code ----
{
 var st=new SqlitePlantStore(Path.Combine(Path.GetTempPath(),"alarm-dup-"+Guid.NewGuid().ToString("N")+".sqlite")); st.Initialize();
 var one=new DesiredAlarm("DUP",Severity.Warning,"t","m"); st.SyncAlarms(new[]{one,one}); st.SyncAlarms(new[]{one,one});
 Check(st.GetNotifications(true,50).Count(n=>n.Code=="DUP")==1,"Notifications: the same code is stored once");
}
// ---- audit fixes: escalation after acknowledge, cement split after a silo change ----
{
 var g=new OverweightGuard{PauseOver=100,AlarmOver=250};
 OverStatus Eval(int over)=>g.Evaluate(true,new[]{new OverInput("CEM1","سمنت",300,300+over,true)},new HashSet<string>());
 Eval(0); Eval(120); var first=Eval(120).Level; g.Acknowledge(); var quiet=Eval(130).Level; Eval(400); var again=Eval(400).Level;
 Check(first==OverLevel.Pause && quiet==OverLevel.None && again==OverLevel.Alarm,"Overweight: a new alarm when an acknowledged excess becomes critical ("+first+"/"+quiet+"/"+again+")");
 var rec=new ConsumptionRecorder(); var t0=DateTimeOffset.UtcNow;
 Dictionary<string,TagValue> W(int kg)=>new(){["CM1OLC"]=new TagValue("CM1OLC",(ushort)kg,SignalQuality.Fresh,t0)};
 rec.Observe(BatchState.Idle,W(0),t0,()=>null,1); rec.Observe(BatchState.Running,W(0),t0,()=>null,1); rec.Redirect(3,200);
 var done=rec.Observe(BatchState.Completed,W(350),t0.AddMinutes(1),()=>null,1);
 var cem=done!.Items.Where(x=>x.Group=="CEM").ToDictionary(x=>x.Material,x=>x.ActualKg);
 Check(cem.GetValueOrDefault("سمنت 1")==200 && cem.GetValueOrDefault("سمنت 3")==150 && cem.Values.Sum()==350,"Silo change: 200 kg booked to silo 1 and 150 kg to silo 3 ("+string.Join(",",cem.Select(x=>x.Key+"="+x.Value))+")");
}
// ---- an alarm that gets worse is new again ----
{
 var st=new SqlitePlantStore(Path.Combine(Path.GetTempPath(),"alarm-esc-"+Guid.NewGuid().ToString("N")+".sqlite")); st.Initialize();
 st.SyncAlarms(new[]{new DesiredAlarm("E",Severity.Warning,"t","m")}); st.AcknowledgeNotification("E","x");
 var again=st.SyncAlarms(new[]{new DesiredAlarm("E",Severity.Critical,"t","m")});
 Check(again.Count==1 && st.UnacknowledgedCount(Severity.Critical)==1,"Notifications: a warning that turns critical raises again and needs a new acknowledgement");
}
// ---- batch that does not finish ----
{
 var w=new DischargeStuckWatch(); var t=DateTimeOffset.UtcNow; TimeSpan p=TimeSpan.FromSeconds(120), m=TimeSpan.FromSeconds(180);
 var flags=new DischargeFlags(true,false,true,true,false,false);
 w.Observe(flags,t,p,m); w.Observe(flags,t.AddSeconds(100),p,m); Check(w.Missing.Count==0,"Stuck watch: quiet before the limit");
 w.Observe(flags,t.AddSeconds(121),p,m); Check(w.Missing.SequenceEqual(new[]{StuckPart.Cement}),"Stuck watch: names the scale that never confirmed empty");
 w.Observe(new(false,false,false,false,true,false),t.AddSeconds(130),p,m); Check(w.Missing.Count==0,"Stuck watch: clears when the flags move");
 w.Observe(new(false,false,false,false,true,false),t.AddSeconds(320),p,m); Check(w.Missing.SequenceEqual(new[]{StuckPart.Mixer}),"Stuck watch: ended but mixer discharge never confirmed");
 var idle=new DischargeStuckWatch(); var none=new DischargeFlags(false,false,false,false,false,false);
 idle.Observe(none,t,p,m); idle.Observe(none,t.AddHours(1),p,m); Check(idle.Missing.Count==0,"Stuck watch: an idle plant is never reported");
}
// ---- aggregate overweight: alert from 100 kg over, naming the aggregate ----
{
 Check(Enumerable.Range(1,4).All(i=>SettingsCatalog.Find($"safety.tol_agg{i}_kg")!.Default=="100"),"Overweight: each aggregate limit defaults to 100 kg");
 Check(new[]{"AGG1","AGG2","AGG3","AGG4","CEM3","WAT","ADD"}.All(k=>SettingsCatalog.Find(OverweightGuard.ToleranceSetting(k)) is not null) && OverweightGuard.ToleranceSetting("AGG2")=="safety.tol_agg2_kg","Overweight: every material row has its own limit setting");
 var g=new OverweightGuard{ToleranceKg=_=>100}; var none=new HashSet<string>();
 OverStatus Eval(decimal sand,decimal gravel) => g.Evaluate(true,new[]{ new OverInput("AGG1","رمل",700,sand,true), new OverInput("AGG2","مازار",300,gravel,true)},none);
 Eval(0,0);
 Eval(790,300); Check(Eval(790,300).Level==OverLevel.None,"Overweight: +90 kg is silent");
 Eval(700,410); var st=Eval(700,410);
 Check(st.Level==OverLevel.Pause && st.Items.Count==1 && st.Items[0].Name=="مازار","Overweight: +110 kg reports that aggregate only");
}
// ---- cement stall detection and silo redirect ----
{
 var w=new CementFlowWatch(); var t=DateTimeOffset.UtcNow; var lim=TimeSpan.FromSeconds(15);
 Check(w.Observe(1,100,t,lim,10) is null && w.Observe(1,104,t.AddSeconds(10),lim,10) is null,"Cement watch: quiet before the limit");
 Check(w.Observe(1,105,t.AddSeconds(16),lim,10) is {Silo:1},"Cement watch: screw running with a flat scale is reported");
 Check(w.Observe(1,105,t.AddSeconds(40),lim,10) is null,"Cement watch: reported once");
 Check(w.Observe(1,150,t.AddSeconds(41),lim,10) is null && w.Observe(1,150,t.AddSeconds(57),lim,10) is not null,"Cement watch: re-arms after cement flowed");
 Check(w.Observe(0,150,t.AddSeconds(58),lim,10) is null && w.Observe(1,150,t.AddSeconds(90),lim,10) is null,"Cement watch: screw off restarts the timer");
}
{
 var cat2=TagCatalog.LoadEmbedded(); var fake=new Propeton.TestSupport.FakeHostLinkPlc();
 var link=new PlcLink(new SerialSettings("COM1",19200,'E',7,2),0,TimeSpan.FromSeconds(1),cat2,CommandRegistry.Build(cat2),true,(_,a)=>SerialTransportFactory.Wrap(fake,a));
 fake.Dm[598]=1;
 var r=await CementRedirect.RunAsync(link,3);
 Check(r.Ok && fake.Dm[598]==0 && fake.Dm[599]==0 && fake.Dm[600]==1 && fake.Dm[601]==0,"Silo redirect: only MCM3AL (D600) is 1 ("+r.Detail+")");
 var order=fake.Frames.Where(x=>x.Substring(3,2)=="WD").Select(x=>x.Substring(5,4)).ToList();
 Check(order.Count==4 && order[^1]=="0600","Silo redirect: the others are cleared before the new one is set");
 var refused=false; try { await link.WriteWordAsync(600,2); } catch(InvalidOperationException) { refused=true; }
 Check(refused,"Silo redirect: the write guard allows only 0/1 in these words");
 var ro=new PlcLink(new SerialSettings("COM1",19200,'E',7,2),0,TimeSpan.FromSeconds(1),cat2,CommandRegistry.Build(cat2),false,(_,a)=>SerialTransportFactory.Wrap(fake,a));
 var before=fake.WriteCount; var r2=await CementRedirect.RunAsync(ro,2);
 Check(!r2.Ok && fake.WriteCount==before,"Silo redirect: nothing is written in read-only mode");
}
{ // cut one material: the gate word, then the shortfall is taken back out of the ladder's compensation
  var cat3=TagCatalog.LoadEmbedded(); var fake=new Propeton.TestSupport.FakeHostLinkPlc();
  Check(new[]{("AGG1","AG1"),("AGG2","AG2"),("AGG3","AG3"),("AGG4","AG4"),("CEM1","CM1"),("CEM2","CM2"),("CEM3","CM3"),("CEM4","CM4"),("WAT","SU1"),("ADD1","KT1"),("ADD2","KT2")}.All(p =>
      GateCut.For(p.Item1) is { } g && g.Skip==cat3.Get(p.Item2+"SKIP").Address.Word && g.Top==cat3.Get(p.Item2+"TOP").Address.Word && g.Hata==cat3.Get(p.Item2+"HATA").Address.Word && g.Inc==cat3.Get(p.Item2+"INC").Address.Word)
      && GateCut.For("AGG5") is null, "Cut: every material maps to its own SKIP/TOP/HATA/INC words of the program's table");
  var link=new PlcLink(new SerialSettings("COM1",19200,'E',7,2),0,TimeSpan.FromSeconds(1),cat3,CommandRegistry.Build(cat3),true,(_,a)=>SerialTransportFactory.Wrap(fake,a));
  fake.Dm[38]=100; fake.Dm[371]=7;
  var (ok,detail,pending)=await GateCut.PressAsync(link,GateCut.For("AGG4")!);
  Check(ok && pending is not null && fake.Dm[640]==1 && fake.WriteCount==1, "Cut: one press writes only AG4SKIP = 1 ("+detail+")");
  Check(await GateCut.SettleAsync(link,pending!) is null && fake.WriteCount==1, "Cut: nothing else is written until the ladder has finished the material");
  fake.Dm[38]=500; fake.Dm[681]=65436; fake.Dm[371]=65000;   // the ladder stored the weight: error -100 and a new correction
  var done=await GateCut.SettleAsync(link,pending!);
  Check(done is { Ok: true } && fake.Dm[681]==0 && fake.Dm[371]==7, "Cut: the shortfall is not carried into the next batch (HATA 0, correction as before)");
  var refused=0; foreach(var (w,v) in new[]{(1057,100),(640,0),(641,1)}/* aggregate HATA 678-681 may take a value: excess compensation */) try { await link.WriteWordAsync(w,(ushort)v); } catch(InvalidOperationException) { refused++; }
  Check(refused==3, "Cut: the write guard allows nothing else in these words ("+refused+")");
  var ro=new PlcLink(new SerialSettings("COM1",19200,'E',7,2),0,TimeSpan.FromSeconds(1),cat3,CommandRegistry.Build(cat3),false,(_,a)=>SerialTransportFactory.Wrap(fake,a));
  var before=fake.WriteCount; var r=await GateCut.PressAsync(ro,GateCut.For("AGG1")!);
  Check(!r.Ok && fake.WriteCount==before, "Cut: nothing is written in read-only mode");
}
{ // cement air shock (D264): off writes 0 and keeps the old time, on gives it back
  var cat4=TagCatalog.LoadEmbedded(); var fake=new Propeton.TestSupport.FakeHostLinkPlc();
  var link=new PlcLink(new SerialSettings("COM1",19200,'E',7,2),0,TimeSpan.FromSeconds(1),cat4,CommandRegistry.Build(cat4),true,(_,a)=>SerialTransportFactory.Wrap(fake,a));
  Check(PlcTimeTable.All.Any(t=>t.Word==CementAirShock.OnTimeWord && t.Timers=="TIM0012") && cat4.Get("MCM1KAY") is not null, "Air shock: D264 is the ladder's shock-on time (TIM0012)");
  fake.Dm[264]=35; int saved=0; var order=new List<string>();
  var off=await CementAirShock.ApplyAsync(link,false,saved,20,v=>{ saved=v; order.Add($"save {v} at D264={fake.Dm[264]}"); });
  Check(off.Ok && fake.Dm[264]==0 && saved==35 && order.SequenceEqual(new[]{"save 35 at D264=35"}), "Air shock: off keeps the old time before writing 0 ("+off.Detail+")");
  var writes=fake.WriteCount; await CementAirShock.ApplyAsync(link,false,saved,20,v=>saved=v);
  Check(fake.WriteCount==writes && saved==35, "Air shock: already off, nothing more is written");
  var on=await CementAirShock.ApplyAsync(link,true,saved,20,v=>saved=v);
  Check(on.Ok && fake.Dm[264]==35, "Air shock: on gives the old time back");
  writes=fake.WriteCount; await CementAirShock.ApplyAsync(link,true,99,20,v=>saved=v);
  Check(fake.WriteCount==writes && fake.Dm[264]==35, "Air shock: a time already in the PLC is left alone");
  fake.Dm[264]=0; await CementAirShock.ApplyAsync(link,true,0,20,v=>saved=v);
  Check(fake.Dm[264]==20, "Air shock: with nothing saved the program's time setting is used");
  var w=new CementFlowWatch(); var t0=DateTimeOffset.UtcNow; var lim=TimeSpan.FromSeconds(15);
  w.Observe(1,100,t0,lim,10); bool before=w.Stalled; w.Observe(1,101,t0.AddSeconds(16),lim,10); bool stuck=w.Stalled; w.Observe(1,150,t0.AddSeconds(18),lim,10);
  Check(!before && stuck && !w.Stalled, "Air shock: the watch says stuck until cement flows again");
}
{ // one lost reply must not look like a lost link: a READ is asked again once, a write never
  var cat5=TagCatalog.LoadEmbedded(); var plc=new Propeton.TestSupport.FakeHostLinkPlc(); plc.Dm[576]=7;
  var lossy=new DroppingTransport(plc);
  var link=new PlcLink(new SerialSettings("COM1",19200,'E',7,2),0,TimeSpan.FromSeconds(1),cat5,CommandRegistry.Build(cat5),true,(_,a)=>SerialTransportFactory.Wrap(lossy,a));
  async Task<TagValue> Read()=>(await link.Reader.ReadAsync(new[]{"MURTBAS"}))["MURTBAS"];
  await Read();
  lossy.Drop=1; lossy.Attempts=0; var one=await Read();
  Check(one.Quality==SignalQuality.Fresh && one.Value==7 && lossy.Attempts==2, "Read retry: one lost reply is asked again and the value stays fresh");
  lossy.Drop=2; lossy.Attempts=0; var two=await Read();
  Check(two.Quality==SignalQuality.Stale && lossy.Attempts==2, "Read retry: two lost replies in a row are a stale value, after exactly one retry");
  lossy.Drop=1; lossy.Attempts=0; var down=await Read();
  Check(down.Quality==SignalQuality.Stale && lossy.Attempts==1, "Read retry: while the link is already down there is no second attempt");
  var back=await Read(); lossy.Drop=1; lossy.Attempts=0;
  Check(back.Quality==SignalQuality.Fresh && await link.ReadWordAsync(576)==7 && lossy.Attempts==2, "Read retry: armed again after a good reply, also for single-word read-back");
  lossy.Drop=1; lossy.Attempts=0; bool lost=false; try{ await link.WriteWordAsync(578,1); }catch(TimeoutException){lost=true;}
  Check(lost && lossy.Attempts==1, "Read retry: a write with a lost reply is never sent twice");
  await Read(); lossy.Drop=1; lossy.Attempts=0; lossy.Failure=()=>new SerialHungException("hung");
  Check((await Read()).Quality==SignalQuality.Stale && lossy.Attempts==1, "Read retry: a hung serial driver is not retried");
  await Read(); lossy.Drop=1; lossy.Attempts=0; lossy.Failure=()=>new InvalidOperationException("The port is closed.");
  Check((await Read()).Quality==SignalQuality.Stale && lossy.Attempts==1, "Read retry: a closed port is not retried");
}
{ // a start the PLC takes back by itself: keep what the PLC showed just before
  var t0=DateTimeOffset.UtcNow; DateTimeOffset At(double s)=>t0.AddSeconds(s);
  Dictionary<string,long> V(long mcmpres)=>new(){["MCMPRES"]=mcmpres};
  var r=new StartAbortRecorder();
  Check(r.State(BatchState.Running,At(0)) is null && !r.Watching, "Start abort: a batch already running when the program opens is not a start");
  r.State(BatchState.Idle,At(1)); r.State(BatchState.Running,At(2));
  Check(r.Watching, "Start abort: idle to running is watched");
  r.Sample(At(2.5),V(0)); r.Sample(At(3),V(1)); r.State(BatchState.UnknownUntilReconciled,At(3.5));
  var a=r.State(BatchState.Idle,At(6));
  Check(a is { SecondsAfterStart: 4, Samples.Count: 2 } && a.Samples[1]["MCMPRES"]==1 && a.Samples[1]["ms"]==1000 && !r.Watching, "Start abort: back to idle by itself gives the samples, a lost link in between does not end the watch");
  Check(r.State(BatchState.Idle,At(7)) is null, "Start abort: reported once");
  r.State(BatchState.StartRequested,At(10)); r.ProgramReset();
  Check(r.State(BatchState.Idle,At(12)) is null, "Start abort: a reset the program sent is not an abort");
  r.State(BatchState.Started,At(20)); r.Sample(At(21),V(0));
  Check(r.State(BatchState.Running,At(51)) is null && !r.Watching && r.State(BatchState.Idle,At(52)) is null, "Start abort: after 30 s the start counts as taken");
}
{ // a read still queued when the user disconnects must not open the port again and keep it busy (port name that does not exist: no hardware)
  var old=SerialDiag.Path; SerialDiag.Path=Path.Combine(Path.GetTempPath(),"diag-"+Guid.NewGuid().ToString("N")+".jsonl");
  var t=SerialTransportFactory.CreateLive(new SerialSettings("COM250",19200,'E',7,2),new HashSet<(int,ushort)>());
  await t.DisposeAsync(); Exception? seen=null;
  try{ await t.ExchangeAsync(HostLink.BuildRead(0,HostLinkArea.Dm,576,1),TimeSpan.FromMilliseconds(200)); }catch(Exception ex){ seen=ex; }
  var log=File.Exists(SerialDiag.Path)?File.ReadAllText(SerialDiag.Path):"";
  Check(seen is ObjectDisposedException && !log.Contains("OPEN_FAIL") && !log.Contains("PORT_OPENED"), "Port: after disconnect a late read never opens the port again ("+seen?.GetType().Name+")");
  try{ File.Delete(SerialDiag.Path);}catch{} SerialDiag.Path=old;
}
{ // compensation report: only what was read back counts as applied
  var at = DateTimeOffset.UtcNow;
  var op = new CompensationOp("a","r",5,1,1,500m,200m,200m,0,800,"مشغل",at,at,"Verified");
  var next = new ConsumptionRecord(0,5,2,at,at,"COMPLETE","R",1m,"","","","","",1,new List<ConsumptionItem>{ new("AGG","ركام 1",1500m,1302m) });
  var t = ReportService.Compensations(new[]{ op, op with { OperationId="b", AppliedKg=null, Status="Unknown" } }, new[]{ next });
  Check(t.Rows.Count==2 && t.Rows[0][6]=="200.0" && t.Rows[0][8]=="300.0" && t.Rows[0][11].Contains("1,302") && t.Rows[1][6]=="—" && t.Rows[1][8]=="غير مؤكد" && t.Rows[1][10].Contains("مجهولة") && t.Rows[0][12]=="مكتملة", "Comp report: applied only when verified, remaining excess and next batch weight shown");
}
{ // one material at a time: an unread run total, an unread scale, and totals left by an earlier order
  var t0 = DateTimeOffset.UtcNow;
  var ctx = new BatchContext(7, 1, "R", 2m, "", "", "", "", "", new decimal[] { 300 }, new decimal[] { 100 }, null, null, 3);
  Dictionary<string, TagValue> Live(DateTimeOffset at, params (string, int)[] v) => v.ToDictionary(x => x.Item1, x => new TagValue(x.Item1, x.Item2, SignalQuality.Fresh, at));
  var rec = new ConsumptionRecorder(); var now = t0;
  foreach (var (kg, i) in new[] { 310, 600, 900 }.Select((v, i) => (v, i + 1)))
  { now = t0.AddSeconds(20 * i); rec.ObserveRun(BatchState.Running, Live(now, ("AG1TOP", kg), ("AG1OLC", i == 1 ? 310 : i == 2 ? 290 : 300), ("CM1OLC", 100), ("MXPER", i)), now, () => ctx, 1); }
  var res = rec.ObserveRun(BatchState.Completed, Live(now, ("AG1TOP", 900), ("AG1OLC", 300), ("CM1OLC", 100), ("MXPER", 3)), now, () => ctx, 1);
  decimal Sum(string g) => res.Sum(r => r.Items.Where(i => i.Group == g).Sum(i => i.ActualKg));
  Check(Sum("AGG") == 900 && Sum("CEM") == 0, $"Material: per-batch weights add to the run total ({Sum("AGG")}); a never-read total is not filled with the biggest weight times three ({Sum("CEM")})");
  Check(res.All(r => r.Status == ConsumptionRecorder.Unwatched), "Material: one unread material marks the batches though the others were read");
  var left = new ConsumptionRecorder(); left.Prime(new Dictionary<string, long> { ["AG1TOP"] = 5000 });
  left.ObserveRun(BatchState.Running, Live(t0, ("AG1TOP", 5300), ("CM1TOP", 100), ("MXPER", 1)), t0, () => ctx, 1);
  Check(left.RunTotal("AG1TOP", 5300) == 300 && left.RunTotal("AG1TOP", 5600) == 600, "Material: the running total leaves out what an earlier order left in the PLC");
}
{ // the record and the order change together or not at all
  var db = Path.Combine(Path.GetTempPath(), "atomic-" + Guid.NewGuid().ToString("N") + ".sqlite"); var st = new SqlitePlantStore(db); st.Initialize();
  int id = st.CreateLiveBatch(new RecipeForm(0, 1, "R", "R", new decimal[] { 1, 0, 0, 0 }, new decimal[] { 1, 0, 0, 0 }, 1, 0, 0), 2, "e"); st.SetLiveBatchesStarted(id, 2);
  void Sql(string x) { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = x; q.ExecuteNonQuery(); }
  string State() { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = "select status||' '||batches_done||' '||(select count(*) from batch_consumption) from live_batches"; return Convert.ToString(q.ExecuteScalar()) ?? ""; }
  var at = DateTimeOffset.UtcNow; ConsumptionRecord R(int n) => new(0, id, n, at.AddMinutes(n), at.AddMinutes(n + 1), "COMPLETE", "R", 1m, "", "", "", "", "", 1, new List<ConsumptionItem> { new("AGG", "ركام 1", 1m, 1m) });
  Sql("CREATE TRIGGER nope BEFORE UPDATE ON live_batches BEGIN SELECT RAISE(ABORT,'disk full'); END;");
  bool threw = false; try { st.SaveBatch(R(1), out _); } catch (SqliteException) { threw = true; }
  Check(threw && State().EndsWith(" 0 0"), "Atomic: when the order cannot be updated the record is not kept either (" + State() + ")");
  Sql("DROP TRIGGER nope;");
  st.SaveBatch(R(2), out var first); var afterSecond = State();
  st.SaveBatch(R(2), out var again);
  Check(first && !again && afterSecond == "COMPLETED_UNSAVED 2 1" && State() == afterSecond, "Atomic: last batch without the one before is not booked, and a retry counts nothing twice (" + State() + ")");
  st.SaveBatch(R(1), out _);
  Check(State() == "COMPLETED 2 2", "Atomic: the missing record completes the order, from the database alone (" + State() + ")");
  st.UpdateLiveBatch(id, "OPERATOR_CANCELLED", null, null, null); st.SaveBatch(R(3), out _);
  Check(State().StartsWith("OPERATOR_CANCELLED"), "Atomic: a late record does not reopen a cancelled order (" + State() + ")");
  SqliteConnection.ClearAllPools(); foreach (var z in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(z); } catch { } }
}
{ // the operator's limit: 149 kg is left to the PLC, 150 and 151 ask (0.25 kg per unit)
  foreach (var kg in new[] { 5, 20, 50, 125, 149, 150, 151 })
  {
    var w = new AggExcessWatch(); var zero = new long[] { 0 }; var done = new long[] { 4000 }; int[] target = { 4000 }, hata = { 0 };
    w.Observe(1, zero, target, 4000, 4000, false, 600, hata); w.Observe(1, zero, target, 4000, 4000, false, 600, hata);
    AggExcess? got = null; for (int i = 0; i < 3; i++) got ??= w.Observe(1, done, target, 8000, 8000 + kg * 4, false, 600, hata);
    Check((got is not null) == (kg >= 150), $"Excess limit: {kg} kg " + (kg >= 150 ? "asks" : "is left to the PLC"));
  }
}
{ // additives and the silo in use are watched by their own words; a restart keeps what was not watched
  var t0 = DateTimeOffset.UtcNow;
  Dictionary<string, TagValue> Live(DateTimeOffset at, params (string, int)[] v) => v.ToDictionary(x => x.Item1, x => new TagValue(x.Item1, x.Item2, SignalQuality.Fresh, at));
  IReadOnlyList<ConsumptionRecord> Run(decimal? additive, decimal[] cement)
  {
    var ctx = new BatchContext(7, 1, "R", 1m, "", "", "", "", "", new decimal[] { 300 }, cement, null, additive, 1);
    var first = new ConsumptionRecorder(); first.ObserveRun(BatchState.Running, Live(t0, ("AG1OLC", 300), ("CM1OLC", 0)), t0, () => ctx, 1);
    var second = new ConsumptionRecorder(); second.Import(System.Text.Json.JsonSerializer.Deserialize<ConsumptionRecorder.Saved>(System.Text.Json.JsonSerializer.Serialize(first.Export()))!);
    var at = t0.AddMinutes(5);   // closed for five minutes
    return second.ObserveRun(BatchState.Completed, Live(at, ("AG1OLC", 300), ("CM1OLC", 0)), at, () => ctx, 1);
  }
  Check(Run(2m, Array.Empty<decimal>()).Single().Status == ConsumptionRecorder.Unwatched, "Watch: an additive the recipe asks for and nobody read marks the batch");
  Check(Run(null, Array.Empty<decimal>()).Single().Status == "COMPLETE", "Watch: no additive in the recipe, no warning");
  Check(Run(null, new decimal[] { 0, 100 }).Single().Status == ConsumptionRecorder.Unwatched, "Watch: silo 1 answering says nothing about silo 2 in use, across a restart too");
}
{ // a 0.10.52 database (compensations without a cycle) upgrades with every row kept, conflicting ones included
  var db = Path.Combine(Path.GetTempPath(), "v19-" + Guid.NewGuid().ToString("N") + ".sqlite"); var st = new SqlitePlantStore(db); st.Initialize();
  using (var c = new SqliteConnection("Data Source=" + db))
  {
    c.Open(); using var q = c.CreateCommand();
    q.CommandText = @"DROP INDEX ux_compensation_event; ALTER TABLE compensation_operations DROP COLUMN cycle;
      ALTER TABLE compensation_operations DROP COLUMN reviewed_by; ALTER TABLE compensation_operations DROP COLUMN reviewed_utc;
      DROP INDEX ux_consumption_run; ALTER TABLE batch_consumption DROP COLUMN run_key; DROP TABLE runtime_state; DELETE FROM schema_migrations WHERE version>=20;
      INSERT INTO compensation_operations VALUES('x','r',3,2,1,500,200,200,0,800,'o','2026-12-01T00:00:00+00:00','2026-12-01T00:00:00+00:00','Verified');
      INSERT INTO compensation_operations VALUES('y','r',3,2,1,500,200,NULL,0,800,'o','2026-12-01T00:00:00+00:00','2026-12-01T00:00:00+00:00','Unknown');";
    q.ExecuteNonQuery();
  }
  SqliteConnection.ClearAllPools(); var up = new SqlitePlantStore(db); var m19 = up.Initialize();
  var kept = up.Compensations(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
  var at = DateTimeOffset.UtcNow;
  Check(m19.Applied.SequenceEqual(new[] { 20, 21 }) && m19.BackupFile is not null && File.Exists(m19.BackupFile) && kept.Count == 2, "Migration 20: backup first, both old rows kept");
  Check(!up.TryReserveCompensation(new CompensationOp("z", "new-run", 3, 2, 1, 500, 200, null, 0, 800, "o", at, at, "Pending", 1)), "Migration 20: a batch compensated by the old version is still refused");
  SqliteConnection.ClearAllPools(); foreach (var z in new[] { db, db + "-wal", db + "-shm", m19.BackupFile ?? db }) { try { File.Delete(z); } catch { } }
}
{ // 0.10.55: the order's own words agree with its records, and a second record of one identity is judged, not dropped
  var db = Path.Combine(Path.GetTempPath(), "id55-" + Guid.NewGuid().ToString("N") + ".sqlite"); var st = new SqlitePlantStore(db); st.Initialize();
  int Order(int n) { int id = st.CreateLiveBatch(new RecipeForm(0, 1, "R", "R", new decimal[] { 1, 0, 0, 0 }, new decimal[] { 1, 0, 0, 0 }, 1, 0, 0), n, "e"); st.SetLiveBatchesStarted(id, n); return id; }
  string Field(int id, string f) { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = $"select {f} from live_batches where id={id}"; return Convert.ToString(q.ExecuteScalar()) ?? ""; }
  int Audit(string type) { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = $"select count(*) from audit_events where event_type='{type}'"; return Convert.ToInt32(q.ExecuteScalar()); }
  var at = DateTimeOffset.UtcNow;
  ConsumptionRecord R(int? order, int n, string status, string? key, decimal kg) => new(0, order, n, at.AddMinutes(n), at.AddMinutes(n + 1), status, "R", 1m, "", "", "", "", "", 1, new List<ConsumptionItem> { new("AGG", "ركام 1", 100m, kg) }) { RunKey = key };
  decimal Kg(int order) => st.LoadOrderConsumption(order).Sum(r => r.Actual("AGG"));
  int a = Order(3);
  st.SaveBatch(R(a, 1, "COMPLETE", "a1", 100), out bool _); st.SaveConsumption(R(a, 2, "INCOMPLETE_CRASH", "a2", 40)); st.SaveBatch(R(a, 3, "COMPLETE", "a3", 100), out bool _);
  Check(Field(a, "status") == "COMPLETED_PARTIAL" && Field(a, "notes") == "completed 2/3; stopped 1" && Field(a, "batches_done") == "3" && st.GetLiveBatches().First().Made == 2,
      $"0.10.55/01: a stopped batch is never counted as completed ({Field(a, "notes")})");
  int b = Order(2);
  st.SaveBatch(R(b, 1, "INCOMPLETE", "b1", 40), out bool _);
  st.StoreBatch(R(b, 1, "COMPLETE", "b1", 100), out SaveOutcome up);
  Check(up == SaveOutcome.Updated && Kg(b) == 100 && Field(b, "batches_done") == "1" && Audit("BATCH_CONSUMPTION_UPDATED") == 1, $"0.10.55/04: the finished record of the same run replaces the partial one, once, with a trace ({up}, {Kg(b)})");
  st.StoreBatch(R(b, 1, "INCOMPLETE_CRASH", "b1", 40), out SaveOutcome late);
  Check(late == SaveOutcome.KeptExisting && Kg(b) == 100 && st.LoadOrderConsumption(b).Single().Status == "COMPLETE", $"0.10.55/05: a late partial record does not take the place of the finished one ({late})");
  st.StoreBatch(R(b, 1, "COMPLETE", "b1", 100), out SaveOutcome same); st.StoreBatch(R(b, 1, "COMPLETE", "b1", 130), out SaveOutcome clash);
  Check(same == SaveOutcome.Duplicate && clash == SaveOutcome.Conflict && Kg(b) == 100 && Audit("BATCH_CONSUMPTION_CONFLICT") == 1, $"Identity: a retry changes nothing, a contradiction is kept for review ({same}, {clash})");
  st.SaveBatch(R(b, 2, "INCOMPLETE", "b2", 40), out bool _); st.StoreBatch(R(b, 2, "COMPLETE", "b2-rest", 60) with { StartedUtc = at.AddMinutes(20), EndedUtc = at.AddMinutes(21) }, out SaveOutcome rest);
  Check(rest == SaveOutcome.Inserted && Kg(b) == 200 && Field(b, "status") == "COMPLETED", $"Identity: the remainder fed by another run adds to the stopped part ({Kg(b)}, {Field(b, "status")})");
  Check(st.LoadOrderConsumption(b).All(r => r.RunKey is not null), "Identity: the run key is read back");
  SqliteConnection.ClearAllPools(); foreach (var z in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(z); } catch { } }
}
{ // 0.10.55/09: a silo change with no weight read keeps the total and invents no split
  var at = DateTimeOffset.UtcNow;
  Dictionary<string, TagValue> Live(params (string, int)[] v) => v.ToDictionary(x => x.Item1, x => new TagValue(x.Item1, x.Item2, SignalQuality.Fresh, at));
  var ctx = new BatchContext(1, 1, "R", 1m, "", "", "", "", "", null, new decimal[] { 300, 0, 0, 0 }, null, null, 1);
  var rec = new ConsumptionRecorder(); rec.ObserveRun(BatchState.Running, Live(("CM1OLC", 0)), at, () => ctx, 1); rec.RedirectUnknown(2);
  var crash = rec.Checkpoint(at, 1)!;
  var back = new ConsumptionRecorder(); back.Import(System.Text.Json.JsonSerializer.Deserialize<ConsumptionRecorder.Saved>(System.Text.Json.JsonSerializer.Serialize(rec.Export()))!);
  var done = back.ObserveRun(BatchState.Completed, Live(("CM1OLC", 300)), at.AddMinutes(1), () => ctx, 1).Single();
  var loose = done.Items.Single(i => i.Material == ConsumptionItem.UnallocatedCement);
  Check(done.Actual("CEM") == 300 && loose.ActualKg == 300 && done.Items.Where(i => i.Group == "CEM" && i != loose).All(i => i.ActualKg == 0),
      $"0.10.55/09: 300 kg in the total, none booked to a silo ({done.Actual("CEM")}, unallocated {loose.ActualKg})");
  Check(CementStock.Consumed(new[] { done }).All(x => x == 0) && StockForecast.AveragePerBatch(new[] { done }).All(x => x == 0), "0.10.55/09: neither the silo ledger nor the forecast takes it as known");
  var slip = Propeton.Infrastructure.Reports.ReportService.BatchSlip(done);
  var sums = Propeton.Infrastructure.Reports.ReportService.MaterialTotals(new[] { done });
  Check(slip.Totals![3].Trim('0', '.', '-') == "" && sums.Totals![4].Trim('0', '.', '-') == "" && slip.Rows.Where(x => x[0].StartsWith("سمنت", StringComparison.Ordinal)).All(x => x[3] == "—"),
      $"0.10.55/09: the reports' total difference counts the unallocated cement; no silo gets a made-up difference ({slip.Totals![3]} / {sums.Totals![4]})");
  var half = done with { Status = "INCOMPLETE", Items = new List<ConsumptionItem> { new("CEM", "سمنت 1", 300, 0), new("CEM", ConsumptionItem.UnallocatedCement, null, 120) } };
  Check(BatchRecovery.Plan(half, out _)!.Lines.Sum(l => l.Remaining) == 180, "0.10.55/09: completing a stopped batch offers the true remainder, not the whole cement again");
  var known = new ConsumptionRecorder(); known.ObserveRun(BatchState.Running, Live(("CM1OLC", 0)), at, () => ctx, 1); known.Redirect(2, 100);
  var split = known.ObserveRun(BatchState.Completed, Live(("CM1OLC", 300)), at.AddMinutes(1), () => ctx, 1).Single();
  Check(split.Items.Single(i => i.Material == "سمنت 1").ActualKg == 100 && split.Items.Single(i => i.Material == "سمنت 2").ActualKg == 200, "Silo change with the weight read: split 100 / 200 as before");
}
{ // a database left by 0.10.53 (schema 20) upgrades to 21 and keeps what it held
  var db = Path.Combine(Path.GetTempPath(), "v20-" + Guid.NewGuid().ToString("N") + ".sqlite"); var st = new SqlitePlantStore(db); st.Initialize();
  var at = DateTimeOffset.UtcNow; new SettingsService(st).Set("safety.agg_excess_kg", "175", "test");
  st.SaveConsumption(new ConsumptionRecord(0, null, 0, at, at, "COMPLETE_PANEL", "R", 1m, "", "", "", "", "", 1, new List<ConsumptionItem> { new("AGG", "ركام 1", 1m, 1m) }));
  void Sql(string sql) { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
  string Scalar(string sql) { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = sql; return Convert.ToString(q.ExecuteScalar()) ?? ""; }
  Sql("drop index ux_consumption_run; alter table batch_consumption drop column run_key; alter table compensation_operations drop column reviewed_by; alter table compensation_operations drop column reviewed_utc; drop table runtime_state; delete from schema_migrations where version>=21");
  SqliteConnection.ClearAllPools(); var up = new SqlitePlantStore(db); up.Initialize();
  Check(Scalar("select count(*) from schema_migrations where version=21") == "1" && Scalar("pragma integrity_check") == "ok" && Scalar("select count(*) from pragma_foreign_key_check") == "0", "Upgrade 20 -> 21: applied once, database sound");
  Check(up.LoadConsumption(at.AddHours(-1), at.AddHours(1)).Count == 1 && new SettingsService(up).Get("safety.agg_excess_kg") == "175", "Upgrade 20 -> 21: records and settings kept");
  Check(Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(db) + ".pre-v*").Length > 0, "Upgrade 20 -> 21: a backup is taken first");
  SqliteConnection.ClearAllPools(); foreach (var z in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(db) + "*")) { try { File.Delete(z); } catch { } }
}
{ // a stopped batch is not a made one; a run is one record however often it is saved, from the panel too
  var db = Path.Combine(Path.GetTempPath(), "final-" + Guid.NewGuid().ToString("N") + ".sqlite"); var st = new SqlitePlantStore(db); st.Initialize();
  int Order(int n) { int id = st.CreateLiveBatch(new RecipeForm(0, 1, "R", "R", new decimal[] { 1, 0, 0, 0 }, new decimal[] { 1, 0, 0, 0 }, 1, 0, 0), n, "e"); st.SetLiveBatchesStarted(id, n); return id; }
  string Status(int id) { using var c = new SqliteConnection("Data Source=" + db); c.Open(); using var q = c.CreateCommand(); q.CommandText = "select status from live_batches where id=" + id; return Convert.ToString(q.ExecuteScalar()) ?? ""; }
  var at = DateTimeOffset.UtcNow;
  ConsumptionRecord R(int? order, int n, string status, string? key, int minute = 0) => new(0, order, n, at.AddMinutes(n + minute), at.AddMinutes(n + minute + 1), status, "R", 1m, "", "", "", "", "", 1, new List<ConsumptionItem> { new("AGG", "ركام 1", 1m, 1m) }) { RunKey = key };
  int a = Order(3);
  st.SaveBatch(R(a, 1, "COMPLETE", "k1"), out _); st.SaveBatch(R(a, 2, "INCOMPLETE_CRASH", "k2"), out _); st.SaveBatch(R(a, 3, "COMPLETE", "k3"), out _);
  Check(Status(a) == "COMPLETED_PARTIAL", "Order: with batch 2 stopped the order is not COMPLETED (" + Status(a) + ")");
  st.SaveBatch(R(a, 2, "COMPLETE", "k4", 10), out _);
  Check(Status(a) == "COMPLETED", "Order: completing the stopped batch later completes it, counted once (" + Status(a) + ")");
  for (int i = 0; i < 10; i++) st.SaveBatch(R(null, 0, "COMPLETE_PANEL", "panel-1"), out _);
  st.SaveBatch(R(null, 0, "COMPLETE_PANEL", "panel-2"), out _);
  int panel = st.LoadConsumption(at.AddHours(-1), at.AddHours(1)).Count(r => r.LiveBatchId is null);
  Check(panel == 2, "Panel: ten retries of one run are one record, another run is another (" + panel + ")");
  var again = R(null, 0, "COMPLETE_PANEL", null, 20); st.SaveConsumption(again); st.SaveConsumption(again);
  Check(st.LoadConsumption(at.AddHours(-1), at.AddHours(1)).Count(r => r.LiveBatchId is null) == 3, "Panel: a file without a run key is not stored twice either");
  using (var c = new SqliteConnection("Data Source=" + db)) { c.Open(); using var q = c.CreateCommand(); q.CommandText = "select count(*) - count(distinct entity_id) from audit_events where event_type='BATCH_CONSUMPTION'"; Check(Convert.ToInt32(q.ExecuteScalar()) == 0, "Audit: one line per stored batch"); }
  // the totals read before START survive a restart for a material not weighed yet
  Dictionary<string, TagValue> Live(params (string, int)[] v) => v.ToDictionary(x => x.Item1, x => new TagValue(x.Item1, x.Item2, SignalQuality.Fresh, at));
  var ctx = new BatchContext(a, 1, "R", 1m, "", "", "", "", "", new decimal[] { 300 }, new decimal[] { 100 }, null, null, 3);
  var rec = new ConsumptionRecorder(); rec.Prime(new Dictionary<string, long> { ["CM1TOP"] = 500 }); rec.ObserveRun(BatchState.Running, Live(("AG1TOP", 10)), at, () => ctx, 1);
  var back = new ConsumptionRecorder(); back.Import(System.Text.Json.JsonSerializer.Deserialize<ConsumptionRecorder.Saved>(System.Text.Json.JsonSerializer.Serialize(rec.Export()))!);
  Check(back.RunTotal("CM1TOP", 620) == 120, "Restore: the total left by the run before is still subtracted (" + back.RunTotal("CM1TOP", 620) + ")");
  // two water channels: one answering does not vouch for the other
  var one = new ConsumptionRecorder(); var wctx = ctx with { AggTarget = null, CemTarget = null, WaterTarget = 100, Cycles = 1 };
  one.ObserveRun(BatchState.Running, Live(("SU1OLC", 50)), at, () => wctx, 1);
  var done = one.ObserveRun(BatchState.Completed, Live(("SU1OLC", 50)), at.AddMinutes(5), () => wctx, 1);
  Check(done.Single().Status == ConsumptionRecorder.Unwatched, "Watch: the second water channel never read marks the batch");
  // compensation review and identity kept in the database
  var op = new CompensationOp("o1", "run-x", null, 1, 1, 500, 200, null, 0, 800, "x", at, at, "Unknown", 1); st.InsertCompensation(op);
  Check(st.UnreviewedCompensation("run-x") is not null && st.UnreviewedCompensation("run-y") is null, "Review: an open result holds its own run only");
  st.MarkCompensationReviewed("o1", "ali");
  Check(st.UnreviewedCompensation("run-x") is null && st.CompensationReviews()["o1"] == "ali", "Review: settled by a named operator, and stays so");
  st.SetRuntime("run_id", "abc"); Check(new SqlitePlantStore(db).GetRuntime("run_id") == "abc", "Run identity: kept in the database");
  var damaged = Path.Combine(Path.GetTempPath(), "dmg-" + Guid.NewGuid().ToString("N")); var files = new Propeton.Infrastructure.Recovery.RecoveryFiles(damaged); File.WriteAllText(files.InflightPath, "{broken");
  Check(files.Load(files.InflightPath) is null && Directory.GetFiles(damaged, "*.damaged-*").Length == 1, "Restore: a damaged file is set aside, not overwritten");
  Directory.Delete(damaged, true); SqliteConnection.ClearAllPools(); foreach (var z in new[] { db, db + "-wal", db + "-shm" }) { try { File.Delete(z); } catch { } }
}
{ // the program stopped reading during a run and the PLC cleared its totals before it came back (8 minutes, seen in the station's database)
  Dictionary<string, TagValue> Live(int agg, int cem, int wat, int mx, DateTimeOffset at) => new[] { ("AG1TOP", agg), ("CM1TOP", cem), ("SU1TOP", wat), ("MXPER", mx) }.ToDictionary(x => x.Item1, x => new TagValue(x.Item1, x.Item2, SignalQuality.Fresh, at));
  var ctx = new BatchContext(7, 1, "R", 2m, "", "", "", "", "", new decimal[] { 1000 }, new decimal[] { 100 }, 80m, null, 5);
  var rec = new ConsumptionRecorder(); var now = DateTimeOffset.UtcNow;
  rec.ObserveRun(BatchState.Running, Live(1000, 0, 0, 1, now), now, () => ctx, 1);
  var res = rec.ObserveRun(BatchState.Completed, Live(0, 0, 0, 0, now.AddMinutes(8)), now.AddMinutes(8), () => ctx, 1);
  Check(res.Count == 5 && res.All(r => r.Status == "COMPLETE_UNWATCHED"), "Unwatched run: missing weights are marked as not seen, not as a complete record ("+string.Join(",",res.Select(r=>r.Status))+")");
  Check(ReportService.StatusAr("COMPLETE_UNWATCHED").Contains("ناقصة") && ReportService.MergeByPour(res).Single().Status == "COMPLETE_UNWATCHED", "Unwatched run: the report says the weights are short");
  var seen = new ConsumptionRecorder();
  for (int i = 1; i <= 5; i++) seen.ObserveRun(BatchState.Running, Live(1000 * i, 100 * i, 80 * i, i, now.AddSeconds(20 * i)), now.AddSeconds(20 * i), () => ctx, 1);
  var ok = seen.ObserveRun(BatchState.Completed, Live(5000, 500, 400, 5, now.AddSeconds(110)), now.AddSeconds(110), () => ctx, 1);
  Check(ok.Count == 5 && ok.All(r => r.Status == "COMPLETE"), "Unwatched run: a run watched throughout stays complete");
}
{ // multi-cycle run the program did not watch: one jump in the run totals holds several batches and must not be booked to one of them
  foreach (var (done, finish) in new[] { (5, BatchState.Idle), (3, BatchState.Idle), (5, BatchState.Completed) })
  {
    var rec = new ConsumptionRecorder(); var now = DateTimeOffset.UtcNow;
    var ctx = new BatchContext(7, 1, "R", 2m, "", "", "", "", "", new decimal[] { 1000 }, new decimal[] { 100 }, 80m, null, 5);
    Dictionary<string, TagValue> Live(int agg, int cem, int wat, int mx) => new[] { ("AG1TOP", agg), ("CM1TOP", cem), ("SU1TOP", wat), ("MXPER", mx) }.ToDictionary(x => x.Item1, x => new TagValue(x.Item1, x.Item2, SignalQuality.Fresh, now));
    rec.ObserveRun(BatchState.Running, Live(0, 0, 0, 1), now, () => ctx, 1);
    var last = Live(1000 * done, 100 * done, 80 * done, done + 1);   // nothing was read in between
    var res = rec.ObserveRun(BatchState.Running, last, now.AddMinutes(6), () => ctx, 1).ToList();
    res.AddRange(rec.ObserveRun(finish, finish == BatchState.Idle ? new Dictionary<string, TagValue>() : last, now.AddMinutes(7), () => ctx, 1));
    decimal Kg(ConsumptionRecord r, string g) => r.Items.Where(i => i.Group == g).Sum(i => i.ActualKg);
    Check(res.Count == done && res.All(r => Kg(r, "AGG") == 1000 && Kg(r, "CEM") == 100 && Kg(r, "WAT") == 80) && res.All(r => r.Status == (finish == BatchState.Completed ? "COMPLETE_ESTIMATED" : "INCOMPLETE_MULTI")),
      $"Multi-cycle blind {done}/5 {finish}: {res.Count} batches of " + string.Join("/", res.Select(r => Kg(r, "AGG").ToString("0"))));
  }
}
{ // pop-ups: reminders and start-up backlog stay on the bell; only urgent or live events open a window
  DesiredAlarm A(string code, Severity sev) => new(code, sev, "t", "m");
  var early = TimeSpan.FromSeconds(3); var later = TimeSpan.FromMinutes(5);
  bool P(string code, Severity sev, TimeSpan t) => NotificationPopupPolicy.ShowsPopup(A(code, sev), t);
  Check(!P("MAINT_DUE_4", Severity.Warning, early) && !P("MAINT_DUE_4", Severity.Warning, later) && !P("BACKUP_OLD", Severity.Warning, later), "Popups: maintenance and backup reminders never open a window");
  Check(!P("PLC_CONNECTION_LOST", Severity.Warning, early) && !P("HEALTH_BELT", Severity.Warning, early), "Popups: nothing that is only a warning opens while the program is starting");
  Check(P("PLC_CONNECTION_LOST", Severity.Warning, later) && P("BATCH_FAULT", Severity.Critical, early) && P("BATCH_UNKNOWN", Severity.Critical, later), "Popups: live warnings and critical faults still open a window");
}

Console.WriteLine(errors.Count==0?"ALL SMOKE TESTS PASSED":"FAILED: "+string.Join(",",errors));
return errors.Count==0?0:1;

sealed class LoopbackPlc : ISerialTransport
{
    public enum Failure { None, Timeout, BadFcs, EndCode04 }
    public Dictionary<(HostLinkArea, int), ushort> Mem = new(); public Failure Mode; public List<string> Sent = new();
    public Task<string> ExchangeAsync(string frame, TimeSpan timeout, CancellationToken ct = default)
    {
        Sent.Add(frame); var f = HostLink.Decode(frame, true);
        if (Mode == Failure.Timeout) throw new TimeoutException("simulated timeout");
        var area = HostLink.AreaOf(f.Header)!.Value; var sb = new System.Text.StringBuilder($"@{f.Unit:00}{f.Header}");
        if (Mode == Failure.EndCode04) sb.Append("04"); else { sb.Append("00"); for (int i = 0; i < f.Count; i++) sb.Append((Mem.TryGetValue((area, f.Start + i), out var w) ? w : (ushort)0).ToString("X4")); }
        var r = OmronHostLinkCodec.AddFcs(sb.ToString());
        if (Mode == Failure.BadFcs) { var chars = r.ToCharArray(); chars[^4] = chars[^4] == '0' ? '1' : '0'; r = new string(chars); }
        return Task.FromResult(r);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
sealed class DroppingTransport(ISerialTransport inner) : ISerialTransport
{
    public int Drop, Attempts;
    public Func<Exception> Failure = () => new TimeoutException("lost reply");
    public Task<string> ExchangeAsync(string frame, TimeSpan timeout, CancellationToken ct = default)
    {
        Attempts++;
        if (Drop > 0) { Drop--; throw Failure(); }
        return inner.ExchangeAsync(frame, timeout, ct);
    }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
