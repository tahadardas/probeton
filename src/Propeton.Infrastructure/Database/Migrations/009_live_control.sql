-- 009: live control session records (engineer authorization is stored in controllers/connection_events), live batches.
CREATE TABLE IF NOT EXISTS live_batches(
  id INTEGER PRIMARY KEY,
  number TEXT NOT NULL UNIQUE,
  recipe_form_code TEXT NOT NULL,
  recipe_name TEXT,
  recipe_snapshot TEXT NOT NULL,
  batches_requested INTEGER NOT NULL DEFAULT 1 CHECK(batches_requested BETWEEN 1 AND 100),
  engineer TEXT NOT NULL,
  status TEXT NOT NULL,
  created_at TEXT NOT NULL,
  start_correlation_id TEXT,
  start_outcome TEXT,
  recipe_sent_to_plc INTEGER NOT NULL DEFAULT 0 CHECK(recipe_sent_to_plc IN (0,1)),
  notes TEXT
);
CREATE INDEX IF NOT EXISTS ix_live_batches_time ON live_batches(created_at DESC);
