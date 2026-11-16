-- 002: structured PLC tag catalog columns + hard read-only policy at database level.
ALTER TABLE plc_tags ADD COLUMN area TEXT;
ALTER TABLE plc_tags ADD COLUMN word_address INTEGER;
ALTER TABLE plc_tags ADD COLUMN bit_index INTEGER;
ALTER TABLE plc_tags ADD COLUMN comment TEXT;
ALTER TABLE plc_tags ADD COLUMN scope TEXT;
ALTER TABLE plc_tags ADD COLUMN evidence_level TEXT;
ALTER TABLE plc_tags ADD COLUMN direction TEXT;
CREATE INDEX IF NOT EXISTS ix_plc_tags_nickname ON plc_tags(nickname);
CREATE INDEX IF NOT EXISTS ix_plc_tags_area_word ON plc_tags(area, word_address);
CREATE TRIGGER IF NOT EXISTS trg_plc_tags_insert_readonly BEFORE INSERT ON plc_tags
WHEN NEW.access_policy <> 'READ_ONLY'
BEGIN SELECT RAISE(ABORT, 'PLC tag write access requires the commissioning workflow'); END;
CREATE TRIGGER IF NOT EXISTS trg_plc_tags_update_readonly BEFORE UPDATE OF access_policy ON plc_tags
WHEN NEW.access_policy <> 'READ_ONLY'
BEGIN SELECT RAISE(ABORT, 'PLC tag write access requires the commissioning workflow'); END;
