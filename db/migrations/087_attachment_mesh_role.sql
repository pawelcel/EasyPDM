-- Migration 087: attachment role "mesh" -- a light GLB of the model, for turning it round in
-- the browser. The CAD add-on tessellates the model it already has open and sends the mesh with
-- the STEP and the picture; the browser never reads the STEP itself (TECHNICAL.md, "The model
-- preview is a picture, not a rendered STEP", explains why that was dropped).
--
-- Single-slot like "image": the mesh shows the model's current shape, so a new upload replaces
-- it, and it goes with the STEP when that is deleted (AttachmentEndpoints.cs).
-- Run: psql -h localhost -U pdm_user -d pdm -f db/migrations/087_attachment_mesh_role.sql

BEGIN;

ALTER TABLE item_attachments
    DROP CONSTRAINT IF EXISTS item_attachments_preview_role_check;

ALTER TABLE item_attachments
    ADD CONSTRAINT item_attachments_preview_role_check
    CHECK (preview_role IN ('pdf', 'step', 'cad', 'drawing', 'image', 'mesh'));

COMMIT;
