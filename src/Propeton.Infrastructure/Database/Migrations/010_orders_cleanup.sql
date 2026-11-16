-- 010: production order data on live batches; remove demo/simulator seed data (children first: foreign keys are enforced).
ALTER TABLE live_batches ADD COLUMN quantity_m3_milli INTEGER;
ALTER TABLE live_batches ADD COLUMN batch_volume_m3_milli INTEGER;
ALTER TABLE live_batches ADD COLUMN customer TEXT;
ALTER TABLE live_batches ADD COLUMN site TEXT;
ALTER TABLE live_batches ADD COLUMN truck TEXT;
ALTER TABLE live_batches ADD COLUMN driver TEXT;
ALTER TABLE live_batches ADD COLUMN batches_done INTEGER NOT NULL DEFAULT 0;
DELETE FROM batch_state_events WHERE batch_id IN (SELECT id FROM production_batches WHERE is_demo=1);
DELETE FROM batch_phases WHERE batch_id IN (SELECT id FROM production_batches WHERE is_demo=1);
DELETE FROM batch_measurements WHERE batch_id IN (SELECT id FROM production_batches WHERE is_demo=1);
DELETE FROM dispatch_tickets WHERE batch_id IN (SELECT id FROM production_batches WHERE is_demo=1);
DELETE FROM production_batches WHERE is_demo=1;
DELETE FROM recipe_versions WHERE recipe_id IN (SELECT id FROM recipes WHERE is_demo=1);
DELETE FROM production_orders WHERE recipe_id IN (SELECT id FROM recipes WHERE is_demo=1) AND id NOT IN (SELECT production_order_id FROM production_batches WHERE production_order_id IS NOT NULL);
DELETE FROM recipes WHERE is_demo=1 AND id NOT IN (SELECT recipe_id FROM production_orders WHERE recipe_id IS NOT NULL) AND code NOT IN (SELECT recipe_code FROM production_batches);
UPDATE plants SET name='مجبل بيتون' WHERE code='DEMO' AND name LIKE '%المحاكاة%';
