BEGIN;

-- Recycle bin. Deleting an item (and whatever goes with it -- a folder's contents) no longer
-- removes it at once: the rows stay, marked with when, by whom and in which deletion
-- (deleted_batch), and an administrator can restore them from Settings -> Recycle bin until
-- system_state.recycle_bin_days have passed; RecycleBinPurgeService then deletes them for good,
-- files included. 0 days switches the bin off: deleting removes at once, as before.
--
-- The table is renamed items_all and `items` becomes a view of the items NOT in the bin. Every
-- existing query keeps reading and writing `items` -- an automatically updatable view, so
-- INSERT/UPDATE/DELETE/RETURNING/FOR UPDATE go through to items_all with its defaults -- and
-- simply stops seeing binned items. Only the code that must see them names items_all: the bin
-- itself, the final delete, the number-sequence rewind (a binned item still owns its number) and
-- moving the file storage (a binned item's files move with the rest).
--
-- A later migration that changes the columns must ALTER TABLE items_all and then re-create the
-- view: a view's `SELECT *` is expanded once, when it is created.
--
-- Structure links of binned items are moved out of item_relations into recycle_bin_relations,
-- so trees, BOMs and "where used" need no filter either: a part used by a binned assembly is a
-- root again while the assembly is in the bin, as it would be after deleting it.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables
               WHERE table_schema = current_schema() AND table_name = 'items' AND table_type = 'BASE TABLE') THEN
        ALTER TABLE items RENAME TO items_all;
    END IF;
END $$;

ALTER TABLE items_all ADD COLUMN IF NOT EXISTS deleted_at    TIMESTAMPTZ;
ALTER TABLE items_all ADD COLUMN IF NOT EXISTS deleted_by    UUID REFERENCES users(id) ON DELETE SET NULL;
ALTER TABLE items_all ADD COLUMN IF NOT EXISTS deleted_batch UUID;

-- One row per deletion: what the person deleted (root_item_id) and when. The items it took with
-- it carry the same id in items_all.deleted_batch. Deleting the root for good takes the row.
CREATE TABLE IF NOT EXISTS recycle_bin_batches (
    id            UUID PRIMARY KEY,
    root_item_id  UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    deleted_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    deleted_by    UUID REFERENCES users(id) ON DELETE SET NULL
);

-- The structure links the deletion took out of item_relations, to put back on restore. No
-- foreign keys: the other end may be deleted for good meanwhile; restore skips such links.
CREATE TABLE IF NOT EXISTS recycle_bin_relations (
    batch_id   UUID NOT NULL REFERENCES recycle_bin_batches(id) ON DELETE CASCADE,
    parent_id  UUID NOT NULL,
    child_id   UUID NOT NULL,
    quantity   NUMERIC,
    position   INTEGER NOT NULL,
    PRIMARY KEY (batch_id, parent_id, child_id)
);

CREATE INDEX IF NOT EXISTS idx_items_all_deleted_batch ON items_all (deleted_batch) WHERE deleted_batch IS NOT NULL;

CREATE OR REPLACE VIEW items AS SELECT * FROM items_all WHERE deleted_at IS NULL;

ALTER TABLE system_state ADD COLUMN IF NOT EXISTS recycle_bin_days INTEGER NOT NULL DEFAULT 30
    CHECK (recycle_bin_days BETWEEN 0 AND 3650);

COMMIT;
