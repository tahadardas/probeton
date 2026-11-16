-- 011: remaining Probeton start-screen fields (service 1/2, extra water, order number). Stored only; not sent to the PLC.
ALTER TABLE live_batches ADD COLUMN service1 TEXT;
ALTER TABLE live_batches ADD COLUMN service2 TEXT;
ALTER TABLE live_batches ADD COLUMN extra_water_kg REAL;
ALTER TABLE live_batches ADD COLUMN order_no TEXT;
