-- 008: separate SIMULATOR from LIVE command attempts, DB-level commissioning gate, unified equipment test runs.
ALTER TABLE command_attempts ADD COLUMN data_mode TEXT NOT NULL DEFAULT 'SIMULATOR' CHECK(data_mode IN ('SIMULATOR','LIVE'));
ALTER TABLE command_attempts ADD COLUMN operator_name TEXT;
ALTER TABLE command_attempts ADD COLUMN completed_at TEXT;
ALTER TABLE command_attempts ADD COLUMN detail TEXT;
ALTER TABLE command_attempts ADD COLUMN target_tag TEXT;
ALTER TABLE command_attempts ADD COLUMN written_value INTEGER;
CREATE TRIGGER IF NOT EXISTS trg_live_commands_need_commissioning
BEFORE INSERT ON command_attempts
WHEN NEW.data_mode = 'LIVE' AND NEW.outcome <> 'REJECTED'
 AND NOT EXISTS (SELECT 1 FROM controllers WHERE commissioning_status = 'COMMISSIONED')
BEGIN SELECT RAISE(ABORT, 'live PLC command attempts require a COMMISSIONED controller'); END;
CREATE INDEX IF NOT EXISTS ix_command_attempts_time ON command_attempts(requested_at DESC);

CREATE TABLE IF NOT EXISTS equipment_test_runs(
  id INTEGER PRIMARY KEY,
  run_id TEXT NOT NULL UNIQUE,
  started_at TEXT NOT NULL,
  elapsed_ms INTEGER NOT NULL DEFAULT 0,
  test_type TEXT NOT NULL CHECK(test_type IN ('OFFLINE_MAPPING','ONLINE_READBACK','ENGINEER_FUNCTIONAL')),
  data_mode TEXT NOT NULL CHECK(data_mode IN ('OFFLINE','SIMULATOR','REAL')),
  engineer TEXT NOT NULL,
  source_profile TEXT NOT NULL DEFAULT 'PI150-04T',
  group_id TEXT NOT NULL,
  test_id TEXT NOT NULL,
  target TEXT NOT NULL,
  observed_state TEXT,
  command_id TEXT,
  preconditions TEXT,
  plc_ack TEXT,
  outcome TEXT NOT NULL CHECK(outcome IN ('PASS','FAIL','NOT_RUN','FIELD_REQUIRED','OUT_OF_SERVICE')),
  evidence TEXT,
  notes TEXT,
  CHECK(NOT (test_type = 'OFFLINE_MAPPING' AND data_mode = 'REAL')),
  CHECK(NOT (test_type = 'ENGINEER_FUNCTIONAL' AND data_mode = 'OFFLINE')),
  CHECK(NOT (test_type = 'ONLINE_READBACK' AND data_mode = 'OFFLINE'))
);
CREATE INDEX IF NOT EXISTS ix_equipment_test_runs_time ON equipment_test_runs(started_at DESC);
CREATE INDEX IF NOT EXISTS ix_equipment_test_runs_test ON equipment_test_runs(test_id, data_mode);
