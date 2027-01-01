-- Earlier versions also of ordinary attachments (Word, Excel, scans), which have no role. Same setting
-- as for CAD files: Settings -> File storage. See FileVersions.cs.
ALTER TABLE item_file_versions ALTER COLUMN preview_role DROP NOT NULL;
