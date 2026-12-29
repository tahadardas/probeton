-- One manual compensation per excess = per (run, weighing cycle), enforced by the database. Rows written by 0.10.52 have no cycle: kept as they are.
ALTER TABLE compensation_operations ADD COLUMN cycle INTEGER NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_compensation_event ON compensation_operations(run_id, cycle)
    WHERE cycle IS NOT NULL AND status IN ('Pending','Writing','Verified','Unknown');
