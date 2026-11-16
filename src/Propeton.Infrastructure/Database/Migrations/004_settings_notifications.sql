-- 004: user-controlled settings (+ audit trail) and notification center.
CREATE TABLE IF NOT EXISTS app_settings(
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  updated_by TEXT NOT NULL DEFAULT 'local'
);
CREATE TABLE IF NOT EXISTS settings_audit(
  id INTEGER PRIMARY KEY,
  key TEXT NOT NULL,
  old_value TEXT,
  new_value TEXT NOT NULL,
  changed_at TEXT NOT NULL,
  changed_by TEXT NOT NULL,
  action TEXT NOT NULL CHECK(action IN ('SET','RESET','IMPORT'))
);
CREATE INDEX IF NOT EXISTS ix_settings_audit_time ON settings_audit(id DESC);
CREATE TABLE IF NOT EXISTS notifications(
  id INTEGER PRIMARY KEY,
  code TEXT NOT NULL,
  severity INTEGER NOT NULL CHECK(severity IN (0,1,2)),
  title TEXT NOT NULL,
  message TEXT NOT NULL,
  first_seen TEXT NOT NULL,
  last_seen TEXT NOT NULL,
  occurrences INTEGER NOT NULL DEFAULT 1,
  active INTEGER NOT NULL DEFAULT 1 CHECK(active IN (0,1)),
  acked_at TEXT,
  acked_by TEXT,
  resolved_at TEXT
);
CREATE INDEX IF NOT EXISTS ix_notifications_active ON notifications(active, severity DESC);
CREATE INDEX IF NOT EXISTS ix_notifications_time ON notifications(first_seen DESC);
