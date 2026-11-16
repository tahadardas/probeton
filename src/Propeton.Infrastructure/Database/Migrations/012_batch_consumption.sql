-- 012: per-batch material consumption (required vs measured) for reports.
CREATE TABLE IF NOT EXISTS batch_consumption(
  id INTEGER PRIMARY KEY,
  live_batch_id INTEGER REFERENCES live_batches(id),
  batch_no INTEGER NOT NULL DEFAULT 1,
  started_at TEXT NOT NULL,
  ended_at TEXT,
  status TEXT NOT NULL,
  recipe_code TEXT, recipe_name TEXT,
  volume_m3_milli INTEGER,
  customer TEXT, site TEXT, truck TEXT, driver TEXT, order_no TEXT,
  weight_divisor INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE IF NOT EXISTS batch_consumption_items(
  id INTEGER PRIMARY KEY,
  consumption_id INTEGER NOT NULL REFERENCES batch_consumption(id) ON DELETE CASCADE,
  group_code TEXT NOT NULL CHECK(group_code IN ('AGG','CEM','WAT','ADD')),
  material TEXT NOT NULL,
  target_kg REAL,
  actual_kg REAL NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_consumption_time ON batch_consumption(started_at DESC);
CREATE INDEX IF NOT EXISTS ix_consumption_items ON batch_consumption_items(consumption_id);
