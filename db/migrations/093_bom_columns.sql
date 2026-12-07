BEGIN;

-- Settings -> BOM: which optional columns the BOM shows (item panel and both CSV exports).
-- Kept as the list of columns switched OFF, so a column added in a later version shows up
-- until an administrator switches it off.
ALTER TABLE system_state ADD COLUMN IF NOT EXISTS bom_hidden_columns TEXT[] NOT NULL DEFAULT '{}';

COMMIT;
