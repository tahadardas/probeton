-- 014: a stopped batch can be completed later (same live batch + batch no), so one batch may own several consumption
-- records (INCOMPLETE segment + COMPLETE completion). Idempotency key becomes the tracked segment (start time).
DROP INDEX IF EXISTS ux_consumption_live_batch_no;
CREATE UNIQUE INDEX IF NOT EXISTS ux_consumption_live_batch_segment
ON batch_consumption(live_batch_id, batch_no, started_at)
WHERE live_batch_id IS NOT NULL AND batch_no > 0;
