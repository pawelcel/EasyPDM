BEGIN;

-- "Report a problem" on a Part or Assembly: anyone signed in says what is wrong, with photos or
-- files, whatever the item's status. Whoever holds the item, its author or an administrator
-- decides. A report never changes the item's status itself.
--   open      -- reported, nobody has decided yet
--   to_fix    -- accepted, waiting for the fix
--   fixed     -- done, in fixed_revision_number
--   rejected  -- no change needed, with the reason in decision_comment
--   withdrawn -- taken back by the person who reported it
-- revision_number is the revision the problem was seen in. This is not client verification
-- (051), which is a client's answer about a released item in one project.
CREATE TABLE IF NOT EXISTS item_problems (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id               UUID NOT NULL REFERENCES items_all(id) ON DELETE CASCADE,
    revision_number       INTEGER,
    description           TEXT NOT NULL,
    status                TEXT NOT NULL DEFAULT 'open'
                          CHECK (status IN ('open', 'to_fix', 'fixed', 'rejected', 'withdrawn')),
    created_by            UUID REFERENCES users(id) ON DELETE SET NULL,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT now(),
    decision_comment      TEXT,
    decided_by            UUID REFERENCES users(id) ON DELETE SET NULL,
    decided_at            TIMESTAMPTZ,
    fixed_revision_number INTEGER
);
CREATE INDEX IF NOT EXISTS idx_item_problems_item ON item_problems (item_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_item_problems_unresolved ON item_problems (item_id)
    WHERE status IN ('open', 'to_fix');

CREATE TABLE IF NOT EXISTS item_problem_attachments (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    problem_id  UUID NOT NULL REFERENCES item_problems(id) ON DELETE CASCADE,
    file_name   TEXT NOT NULL,
    file_path   TEXT NOT NULL UNIQUE,
    file_size   BIGINT,
    uploaded_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS idx_item_problem_attachments_problem ON item_problem_attachments (problem_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON item_problems TO CURRENT_USER;
GRANT SELECT, INSERT, UPDATE, DELETE ON item_problem_attachments TO CURRENT_USER;

ALTER TABLE notifications DROP CONSTRAINT IF EXISTS notifications_type_check;
ALTER TABLE notifications ADD CONSTRAINT notifications_type_check CHECK (type IN (
    'status_review', 'status_released', 'status_regressed', 'new_revision',
    'project_assigned', 'project_unassigned', 'project_deleted',
    'password_changed', 'low_disk_space', 'sample_project',
    'client_verification_needs_work', 'client_verification_verified',
    'cad_transfer_finished', 'assembly_assigned', 'progress_reviewed',
    'problem_reported', 'problem_decided'
));

COMMIT;
