-- A tracked run has its own key, so a record saved twice (retry, restart) is one record, from the panel too. Older rows keep NULL.
ALTER TABLE batch_consumption ADD COLUMN run_key TEXT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_consumption_run ON batch_consumption(run_key, batch_no) WHERE run_key IS NOT NULL;
-- An unconfirmed compensation is settled by a named operator, not by pressing again.
ALTER TABLE compensation_operations ADD COLUMN reviewed_by TEXT NULL;
ALTER TABLE compensation_operations ADD COLUMN reviewed_utc TEXT NULL;
CREATE TABLE IF NOT EXISTS runtime_state(key TEXT PRIMARY KEY, value TEXT NOT NULL);
