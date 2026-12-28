-- Keeping the CAD and drawing files that a new upload of the same revision replaces (off unless an
-- administrator turns it on: Settings -> File storage). The current file stays in item_attachments;
-- a row here is one that was replaced or removed, with its file still in the storage where it was.
-- See FileVersions.cs.
BEGIN;

DO $$
BEGIN
    EXECUTE format($t$
CREATE TABLE IF NOT EXISTS item_file_versions (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id          UUID NOT NULL REFERENCES %I(id) ON DELETE CASCADE,
    preview_role     TEXT NOT NULL CHECK (preview_role IN ('cad', 'drawing')),
    file_name        TEXT NOT NULL,
    file_path        TEXT NOT NULL UNIQUE,
    file_hash        TEXT,
    file_size        BIGINT,
    revision_number  INTEGER,
    content_version  TEXT,
    uploaded_at      TIMESTAMPTZ,
    uploaded_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    replaced_at      TIMESTAMPTZ NOT NULL DEFAULT change_time(),
    replaced_by      UUID REFERENCES users(id) ON DELETE SET NULL
)$t$, CASE WHEN to_regclass('items_all') IS NOT NULL THEN 'items_all' ELSE 'items' END);
END $$;
CREATE INDEX IF NOT EXISTS idx_item_file_versions_item ON item_file_versions (item_id);

ALTER TABLE system_state ADD COLUMN IF NOT EXISTS keep_file_versions BOOLEAN NOT NULL DEFAULT false;
-- How many replaced versions of one file stay; NULL = all of them.
ALTER TABLE system_state ADD COLUMN IF NOT EXISTS file_versions_limit INTEGER
    CHECK (file_versions_limit BETWEEN 1 AND 1000);

-- An earlier version put back as the current file.
ALTER TABLE item_attachment_history DROP CONSTRAINT IF EXISTS item_attachment_history_action_check;
ALTER TABLE item_attachment_history ADD CONSTRAINT item_attachment_history_action_check
    CHECK (action IN ('added', 'removed', 'restored'));

COMMIT;
