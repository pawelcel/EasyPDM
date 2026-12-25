-- Which status change or client verification is the latest was decided by its time. A server whose
-- clock was put back wrote newer entries under older times: a new revision took the approval of
-- the one before it onto its drawing, and an outdated client's answer counted as the current one.
-- seq is the order in which the entries were made, whatever the clock said; the times stay as
-- they are, for people to read. Entries from before this get their order from their time.
BEGIN;

ALTER TABLE item_status_history       ADD COLUMN IF NOT EXISTS seq BIGINT;
ALTER TABLE item_client_verifications ADD COLUMN IF NOT EXISTS seq BIGINT;

UPDATE item_status_history h SET seq = o.n
FROM (SELECT id, row_number() OVER (ORDER BY changed_at, id) AS n FROM item_status_history) o
WHERE o.id = h.id;
UPDATE item_client_verifications v SET seq = o.n
FROM (SELECT id, row_number() OVER (ORDER BY created_at, id) AS n FROM item_client_verifications) o
WHERE o.id = v.id;

CREATE SEQUENCE IF NOT EXISTS item_status_history_seq       OWNED BY item_status_history.seq;
CREATE SEQUENCE IF NOT EXISTS item_client_verifications_seq OWNED BY item_client_verifications.seq;
SELECT setval('item_status_history_seq',       (SELECT COALESCE(max(seq), 0) + 1 FROM item_status_history), false);
SELECT setval('item_client_verifications_seq', (SELECT COALESCE(max(seq), 0) + 1 FROM item_client_verifications), false);

ALTER TABLE item_status_history       ALTER COLUMN seq SET DEFAULT nextval('item_status_history_seq'),
                                      ALTER COLUMN seq SET NOT NULL;
ALTER TABLE item_client_verifications ALTER COLUMN seq SET DEFAULT nextval('item_client_verifications_seq'),
                                      ALTER COLUMN seq SET NOT NULL;

COMMIT;
