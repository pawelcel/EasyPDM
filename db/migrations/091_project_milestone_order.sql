BEGIN;

-- The order of a project's milestones (project view -> Project milestones, dragged like BOM
-- rows): one list for the company's milestones and the project's own, so an own milestone can
-- sit between two of the company's. NULL everywhere = the default order (the company's in their
-- order, then the project's own in theirs). Once the project has been reordered, every milestone
-- it had then has a position; one the company adds later has none and comes last until the
-- project moves it.
ALTER TABLE project_milestones ADD COLUMN IF NOT EXISTS position INTEGER;

COMMIT;
