-- 005: legacy-style recipe form (per-aggregate kg, cement per silo, water, additive) and cement-silo selection (local only).
CREATE TABLE IF NOT EXISTS recipe_forms(
  id INTEGER PRIMARY KEY,
  number INTEGER NOT NULL UNIQUE,
  name TEXT NOT NULL,
  code TEXT NOT NULL UNIQUE,
  agg1_kg REAL NOT NULL DEFAULT 0, agg2_kg REAL NOT NULL DEFAULT 0, agg3_kg REAL NOT NULL DEFAULT 0, agg4_kg REAL NOT NULL DEFAULT 0,
  cement1_kg REAL NOT NULL DEFAULT 0, cement2_kg REAL NOT NULL DEFAULT 0, cement3_kg REAL NOT NULL DEFAULT 0, cement4_kg REAL NOT NULL DEFAULT 0,
  water_kg REAL NOT NULL DEFAULT 0,
  additive_kg REAL NOT NULL DEFAULT 0,
  additive_pct REAL NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS cement_silo_selection(
  silo INTEGER PRIMARY KEY CHECK(silo BETWEEN 1 AND 4),
  mode TEXT NOT NULL DEFAULT 'عادي',
  selected INTEGER NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL
);
INSERT OR IGNORE INTO cement_silo_selection(silo,mode,selected,updated_at) VALUES (1,'عادي',0,'1970-01-01T00:00:00Z'),(2,'عادي',0,'1970-01-01T00:00:00Z'),(3,'عادي',0,'1970-01-01T00:00:00Z'),(4,'عادي',0,'1970-01-01T00:00:00Z');
