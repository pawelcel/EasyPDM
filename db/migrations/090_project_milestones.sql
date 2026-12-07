BEGIN;

-- Milestones per project (project view -> Milestones). A project's list is the company's
-- milestones (Settings -> Milestones, project_id NULL) that the project has not switched off,
-- followed by milestones of its own (project_id set), in their own order. That list is what the
-- project's assemblies report progress on in My work and what their progress is the mean of.
-- Any milestone of the list can have a due date for the project. Both live in
-- project_milestones, one row per project and milestone, made when the project first changes
-- something about it; no row = on, no due date. A project's own milestone has one name, in the
-- project's main language; deleting the project deletes its milestones.
ALTER TABLE milestones ADD COLUMN IF NOT EXISTS project_id UUID REFERENCES projects(id) ON DELETE CASCADE;
CREATE INDEX IF NOT EXISTS idx_milestones_project ON milestones (project_id);

CREATE TABLE IF NOT EXISTS project_milestones (
    project_id    UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    milestone_id  INTEGER NOT NULL REFERENCES milestones(id) ON DELETE CASCADE,
    disabled      BOOLEAN NOT NULL DEFAULT false,
    due_date      DATE,
    PRIMARY KEY (project_id, milestone_id)
);

COMMIT;
