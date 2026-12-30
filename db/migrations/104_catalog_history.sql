-- Who changed what in projects, clients, manufacturers, processes and materials (CatalogHistory.cs).
-- entity_id has no foreign key on purpose: the entry about a deletion must outlive what was deleted,
-- and entity_name says what it was called then.
-- part: empty for the entry itself, else what inside it was changed (contact, name2, folder, file,
-- product_type, milestone, team, ...), with its name in label.
-- For the phone, e-mail, address and position of a contact only the fact of the change is kept, never
-- the values: a person's data must not stay here after the person was deleted from the catalog.
BEGIN;

CREATE TABLE IF NOT EXISTS catalog_history (
    id          BIGSERIAL PRIMARY KEY,
    kind        TEXT NOT NULL CHECK (kind IN ('project', 'client', 'manufacturer', 'process', 'material')),
    entity_id   TEXT NOT NULL,
    entity_name TEXT NOT NULL,
    change      TEXT NOT NULL CHECK (change IN ('created', 'deleted', 'changed', 'added', 'removed')),
    part        TEXT NOT NULL DEFAULT '',
    label       TEXT,
    field       TEXT,
    old_value   TEXT,
    new_value   TEXT,
    user_id     UUID REFERENCES users(id) ON DELETE SET NULL,
    at          TIMESTAMPTZ NOT NULL DEFAULT change_time()
);
CREATE INDEX IF NOT EXISTS idx_catalog_history_entity ON catalog_history (kind, entity_id, id);
CREATE INDEX IF NOT EXISTS idx_catalog_history_kind   ON catalog_history (kind, id);

COMMIT;
