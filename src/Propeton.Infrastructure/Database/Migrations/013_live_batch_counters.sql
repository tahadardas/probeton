-- 013: distinguish commands that started a batch from batches actually completed and recorded from PLC signals.
ALTER TABLE live_batches ADD COLUMN batches_started INTEGER NOT NULL DEFAULT 0 CHECK(batches_started >= 0);

-- Before v13, batches_done was advanced when START was acknowledged. Preserve that fact as "started",
-- then rebuild "done" only from durable COMPLETE consumption records.
UPDATE live_batches SET batches_started = MIN(batches_requested, MAX(0, batches_done));
UPDATE live_batches
SET batches_done = MIN(
  batches_started,
  (SELECT COUNT(*) FROM batch_consumption c
   WHERE c.live_batch_id = live_batches.id AND c.status LIKE 'COMPLETE%')
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_consumption_live_batch_no
ON batch_consumption(live_batch_id, batch_no)
WHERE live_batch_id IS NOT NULL AND batch_no > 0;

CREATE TRIGGER IF NOT EXISTS trg_live_batch_counters_insert
BEFORE INSERT ON live_batches
WHEN NEW.batches_done < 0 OR NEW.batches_started < 0
  OR NEW.batches_done > NEW.batches_started OR NEW.batches_started > NEW.batches_requested
BEGIN
  SELECT RAISE(ABORT, 'invalid live batch counters');
END;

CREATE TRIGGER IF NOT EXISTS trg_live_batch_counters_update
BEFORE UPDATE OF batches_requested,batches_started,batches_done ON live_batches
WHEN NEW.batches_done < 0 OR NEW.batches_started < 0
  OR NEW.batches_done > NEW.batches_started OR NEW.batches_started > NEW.batches_requested
BEGIN
  SELECT RAISE(ABORT, 'invalid live batch counters');
END;
