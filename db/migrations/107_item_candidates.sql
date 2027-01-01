-- Candidates: a person's own version of an item's CAD file, kept beside the valid one until the
-- project's lead picks it (CandidateEndpoints.cs). Sending one changes nothing on the item, so it
-- works also while somebody else holds the item.
-- submitted_at is set once all files have arrived; until then nobody sees the candidate.
-- based_on: the item_cad_versions row the work started from, NULL when the server cannot tell.
-- bom: [{"itemId": ..., "quantity": ...}], NULL when the candidate says nothing about the BOM.
-- properties: mass and material as the CAD program gives them.
BEGIN;

DO $$
BEGIN
    EXECUTE format($t$
CREATE TABLE IF NOT EXISTS item_candidates (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id         UUID NOT NULL REFERENCES %I(id) ON DELETE CASCADE,
    created_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    submitted_at    TIMESTAMPTZ,
    revision_number INTEGER,
    based_on        UUID,
    comment         TEXT,
    bom             JSONB,
    properties      JSONB NOT NULL DEFAULT '{}'
)$t$, CASE WHEN to_regclass('items_all') IS NOT NULL THEN 'items_all' ELSE 'items' END);
END $$;
CREATE INDEX IF NOT EXISTS idx_item_candidates_item ON item_candidates (item_id);

CREATE TABLE IF NOT EXISTS item_candidate_files (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    candidate_id    UUID NOT NULL REFERENCES item_candidates(id) ON DELETE CASCADE,
    preview_role    TEXT NOT NULL CHECK (preview_role IN ('cad', 'drawing', 'pdf', 'step', 'image', 'mesh')),
    file_name       TEXT NOT NULL,
    file_path       TEXT NOT NULL UNIQUE,
    file_hash       TEXT,
    file_size       BIGINT,
    content_version TEXT,
    sheet_layout    TEXT
);
CREATE INDEX IF NOT EXISTS idx_item_candidate_files_candidate ON item_candidate_files (candidate_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON item_candidates TO CURRENT_USER;
GRANT SELECT, INSERT, UPDATE, DELETE ON item_candidate_files TO CURRENT_USER;

-- candidate_accepted: new_value is whose candidate became the item's file.
ALTER TABLE item_change_history DROP CONSTRAINT IF EXISTS item_change_history_change_check;
ALTER TABLE item_change_history ADD CONSTRAINT item_change_history_change_check
    CHECK (change IN ('name', 'property_set', 'property_removed', 'tag_added', 'tag_removed',
                      'bom_added', 'bom_quantity', 'bom_removed', 'folder_added', 'folder_removed', 'project',
                      'candidate_accepted'));

ALTER TABLE notifications DROP CONSTRAINT IF EXISTS notifications_type_check;
ALTER TABLE notifications ADD CONSTRAINT notifications_type_check CHECK (type IN (
    'status_review', 'status_released', 'status_regressed', 'new_revision',
    'project_assigned', 'project_unassigned', 'project_deleted',
    'password_changed', 'low_disk_space', 'backup_incomplete', 'backup_failed', 'sample_project',
    'client_verification_needs_work', 'client_verification_verified',
    'cad_transfer_finished', 'assembly_assigned', 'progress_reviewed',
    'problem_reported', 'problem_decided', 'candidate_sent', 'candidate_decided'
));

COMMIT;
