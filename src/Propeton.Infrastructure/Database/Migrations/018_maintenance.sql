-- 018: maintenance and traceability. Equipment, recurring plans, an append-only service log (voiding keeps the row), replaced parts, and runtime counters.
-- runtime_source: NONE | BATCH | BITS:NAME1,NAME2 (see MaintEquipment).
CREATE TABLE IF NOT EXISTS maint_equipment(
  id INTEGER PRIMARY KEY,
  code TEXT NOT NULL UNIQUE,
  name TEXT NOT NULL,
  grp TEXT NOT NULL DEFAULT '',
  runtime_source TEXT NOT NULL DEFAULT 'NONE',
  active INTEGER NOT NULL DEFAULT 1,
  sort INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS maint_runtime(
  equipment_id INTEGER PRIMARY KEY REFERENCES maint_equipment(id),
  seconds REAL NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS maint_plans(
  id INTEGER PRIMARY KEY,
  equipment_id INTEGER NOT NULL REFERENCES maint_equipment(id),
  task TEXT NOT NULL,
  kind INTEGER NOT NULL CHECK(kind BETWEEN 1 AND 6),
  every_days INTEGER, every_hours REAL, every_batches INTEGER, every_m3 REAL,
  active INTEGER NOT NULL DEFAULT 1,
  base_date TEXT NOT NULL,
  base_hours REAL NOT NULL DEFAULT 0, base_batches INTEGER NOT NULL DEFAULT 0, base_m3 REAL NOT NULL DEFAULT 0,
  created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS maint_events(
  id INTEGER PRIMARY KEY,
  equipment_id INTEGER NOT NULL REFERENCES maint_equipment(id),
  kind INTEGER NOT NULL CHECK(kind BETWEEN 1 AND 6),
  performed_at TEXT NOT NULL,
  technician TEXT NOT NULL,
  description TEXT NOT NULL DEFAULT '',
  lubricant TEXT NOT NULL DEFAULT '',
  lube_point TEXT NOT NULL DEFAULT '',
  downtime_min INTEGER NOT NULL DEFAULT 0,
  plan_id INTEGER REFERENCES maint_plans(id),
  usage_hours REAL NOT NULL DEFAULT 0, usage_batches INTEGER NOT NULL DEFAULT 0, usage_m3 REAL NOT NULL DEFAULT 0,
  recorded_by TEXT NOT NULL DEFAULT '',
  created_at TEXT NOT NULL,
  voided INTEGER NOT NULL DEFAULT 0,
  void_reason TEXT NOT NULL DEFAULT '',
  voided_by TEXT NOT NULL DEFAULT '',
  voided_at TEXT
);
CREATE INDEX IF NOT EXISTS ix_maint_events_eq ON maint_events(equipment_id, performed_at DESC);
CREATE INDEX IF NOT EXISTS ix_maint_events_plan ON maint_events(plan_id);
CREATE TABLE IF NOT EXISTS maint_parts(
  id INTEGER PRIMARY KEY,
  event_id INTEGER NOT NULL REFERENCES maint_events(id) ON DELETE CASCADE,
  part_name TEXT NOT NULL,
  part_no TEXT NOT NULL DEFAULT '',
  qty REAL NOT NULL CHECK(qty > 0),
  unit TEXT NOT NULL DEFAULT '',
  note TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS ix_maint_parts_event ON maint_parts(event_id);
-- a logged service can never be edited, only voided with a reason
CREATE TRIGGER IF NOT EXISTS trg_maint_events_no_delete BEFORE DELETE ON maint_events BEGIN SELECT RAISE(ABORT, 'maintenance records cannot be deleted; void them instead'); END;
CREATE TRIGGER IF NOT EXISTS trg_maint_events_immutable BEFORE UPDATE OF equipment_id,kind,performed_at,technician,description,lubricant,lube_point,downtime_min,plan_id,usage_hours,usage_batches,usage_m3,recorded_by,created_at ON maint_events
BEGIN SELECT RAISE(ABORT, 'maintenance records are immutable'); END;

-- Default equipment (editable in the program). Runtime bits are PLC output names from the PI150-04T symbol table.
INSERT OR IGNORE INTO maint_equipment(code,name,grp,runtime_source,sort) VALUES
 ('MIXER','الخلاط','الخلط','BATCH',1),
 ('WBELT','سير الوزن','الوزن والنقل','BITS:QWB1ST,QWB2ST',2),
 ('IBELT','السير الصاعد','الوزن والنقل','BITS:QBESLST',3),
 ('SCREW1','لولب الإسمنت 1','الإسمنت','BITS:QCM1ST',4),
 ('SCREW2','لولب الإسمنت 2','الإسمنت','BITS:QCM2ST',5),
 ('SCREW3','لولب الإسمنت 3','الإسمنت','BITS:QCM3ST',6),
 ('SCREW4','لولب الإسمنت 4','الإسمنت','BITS:QCM4ST',7),
 ('ADDPUMP','مضخة المضاف','الماء والمضاف','BITS:QKT1ST,QKT2ST',8),
 ('WATERPUMP','مضخة الماء','الماء والمضاف','NONE',9),
 ('GATES','بوابات الركام الهوائية','الركام','NONE',10),
 ('LOADCELL','خلايا الوزن','الوزن والنقل','NONE',11),
 ('COMP','الكمبريسور','الهواء','NONE',12),
 ('OTHER','معدات أخرى','عام','NONE',99);
-- Default recurring plans are seeded by the program on first start (SqlitePlantStore.SeedMaintenancePlans), using the real usage counters as baseline.
