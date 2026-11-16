-- All recorded diagnostics here are documentation/offline checks. No live PLC test may be inferred.
CREATE TABLE IF NOT EXISTS equipment_diagnostic_runs(
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    occurred_at_utc TEXT NOT NULL,
    diagnostic_id TEXT NOT NULL,
    verdict TEXT NOT NULL,
    details TEXT NOT NULL,
    reference_source TEXT NOT NULL,
    is_physical_test INTEGER NOT NULL DEFAULT 0 CHECK(is_physical_test = 0),
    operator_note TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS ix_equipment_diagnostics_time ON equipment_diagnostic_runs(occurred_at_utc DESC);
