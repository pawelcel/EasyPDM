-- Administrators are told when the automatic backup had to be made without some files (the
-- database names them, the storage did not have them). See ScheduledBackupService.cs.
BEGIN;

ALTER TABLE notifications DROP CONSTRAINT IF EXISTS notifications_type_check;
ALTER TABLE notifications ADD CONSTRAINT notifications_type_check CHECK (type IN (
    'status_review', 'status_released', 'status_regressed', 'new_revision',
    'project_assigned', 'project_unassigned', 'project_deleted',
    'password_changed', 'low_disk_space', 'backup_incomplete', 'sample_project',
    'client_verification_needs_work', 'client_verification_verified',
    'cad_transfer_finished', 'assembly_assigned', 'progress_reviewed',
    'problem_reported', 'problem_decided'
));

COMMIT;
