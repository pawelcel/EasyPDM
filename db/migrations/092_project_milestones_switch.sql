BEGIN;

-- Milestones on or off per project (project view -> Project milestones, the switch at the top). They apply in a project when
-- they are on in Settings AND in the project; off in either, its assemblies report one percentage
-- in My work, as with milestones off everywhere. The project's list and due dates stay for when
-- they are switched back on.
ALTER TABLE projects ADD COLUMN IF NOT EXISTS milestones_enabled BOOLEAN NOT NULL DEFAULT true;

COMMIT;
