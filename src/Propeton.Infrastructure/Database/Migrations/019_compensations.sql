-- One row per manual aggregate compensation: written before the PLC is, so a crash leaves a trace that blocks a second send.
CREATE TABLE IF NOT EXISTS compensation_operations(
    operation_id TEXT PRIMARY KEY,
    run_id TEXT NOT NULL,
    order_id INTEGER NULL,
    batch_no INTEGER NOT NULL,
    material INTEGER NOT NULL,
    detected_kg REAL NOT NULL,
    requested_kg REAL NOT NULL,
    applied_kg REAL NULL,
    previous_raw INTEGER NOT NULL,
    expected_raw INTEGER NOT NULL,
    operator TEXT NOT NULL,
    created_utc TEXT NOT NULL,
    updated_utc TEXT NOT NULL,
    status TEXT NOT NULL CHECK(status IN ('Pending','Writing','Verified','Unknown','Rejected','Cancelled'))
);
CREATE INDEX IF NOT EXISTS ix_compensation_batch ON compensation_operations(order_id, batch_no);
