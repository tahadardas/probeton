-- 003: observed batch state transitions (observer only; never a command record).
CREATE TABLE IF NOT EXISTS batch_state_events(
  id INTEGER PRIMARY KEY,
  batch_id INTEGER REFERENCES production_batches(id),
  observed_at TEXT NOT NULL,
  from_state TEXT NOT NULL,
  to_state TEXT NOT NULL,
  reason TEXT NOT NULL,
  source TEXT NOT NULL CHECK(source IN ('SIMULATOR','PLC_OBSERVED')),
  quality TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_batch_state_events_batch ON batch_state_events(batch_id, observed_at);
