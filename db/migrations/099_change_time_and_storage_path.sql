-- The history of an item is ordered by time, and the time was now(): when the transaction began.
-- Of two people saving at once, the one who began first may well get the item second, and the
-- history then showed the changes the other way round. change_time() is the time of the first
-- entry a transaction makes, which is after it got hold of the item. All entries of one
-- transaction still share it: a release and the ownership it gives up are one event.
BEGIN;

CREATE OR REPLACE FUNCTION change_time() RETURNS timestamptz
LANGUAGE plpgsql VOLATILE AS $$
DECLARE
    t text := current_setting('easypdm.change_time', true);
BEGIN
    IF t IS NULL OR t = '' THEN
        t := clock_timestamp()::text;
        PERFORM set_config('easypdm.change_time', t, true);
    END IF;
    RETURN t::timestamptz;
END
$$;

ALTER TABLE item_revision_comments  ALTER COLUMN created_at SET DEFAULT change_time();
ALTER TABLE item_status_history     ALTER COLUMN changed_at SET DEFAULT change_time();
ALTER TABLE item_attachment_history ALTER COLUMN at         SET DEFAULT change_time();
ALTER TABLE item_owner_history      ALTER COLUMN at         SET DEFAULT change_time();
ALTER TABLE item_change_history     ALTER COLUMN at         SET DEFAULT change_time();
-- Compared with the status history when an item is restored from the bin.
ALTER TABLE recycle_bin_batches     ALTER COLUMN deleted_at SET DEFAULT change_time();

-- The folder that has been marked as the file storage (StorageSettings.cs).
ALTER TABLE system_state ADD COLUMN IF NOT EXISTS storage_path TEXT;

COMMIT;
