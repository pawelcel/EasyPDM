-- The history of an item also tells who changed the BOM of an assembly, who put a part or assembly
-- in a folder or took it out, and who moved it to another project (StructureHistory.cs).
-- bom_*: prop_key is the component's number and name as they were, old_value/new_value its quantity.
-- folder_*, project: old_value/new_value is the name of the folder or project.
-- It is a log only: the BOM itself has no versions.
BEGIN;

ALTER TABLE item_change_history DROP CONSTRAINT IF EXISTS item_change_history_change_check;
ALTER TABLE item_change_history ADD CONSTRAINT item_change_history_change_check
    CHECK (change IN ('name', 'property_set', 'property_removed', 'tag_added', 'tag_removed',
                      'bom_added', 'bom_quantity', 'bom_removed', 'folder_added', 'folder_removed', 'project'));

-- Whether the history says that the deletion broke this link, so that restoring it is told as well.
ALTER TABLE recycle_bin_relations ADD COLUMN IF NOT EXISTS in_history BOOLEAN NOT NULL DEFAULT false;

COMMIT;
