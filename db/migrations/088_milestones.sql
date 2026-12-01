BEGIN;

-- Milestones of an assembly's work (Settings -> Milestones, My work): one list for the whole
-- company, in the order they are done, which an administrator can rename, reorder, extend or
-- switch off (system_state.milestones_enabled). A progress entry reports on one milestone
-- (item_progress.milestone_id); an assembly's overall progress is the mean over the milestones
-- that apply to it, and a milestone marked "not applicable" for one assembly
-- (item_milestone_skips) is left out of that mean and skipped in its My work.
--
-- Names are kept per documentation language (Settings -> Language), as processes' are: written in
-- the default language, the others are translations, and My work shows each project's milestones
-- in that project's main language (or the default one when there is no translation). Deleting a
-- language takes its names with it, so the API refuses while a milestone has its only name there.
-- Deleting a milestone keeps the entries written against it (milestone_id becomes NULL); they stay
-- in the history but count towards nothing.
CREATE TABLE IF NOT EXISTS milestones (
    id          SERIAL PRIMARY KEY,
    position    INTEGER NOT NULL,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS milestone_texts (
    milestone_id  INTEGER NOT NULL REFERENCES milestones(id) ON DELETE CASCADE,
    language_id   INTEGER NOT NULL REFERENCES project_languages(id) ON DELETE CASCADE,
    name          TEXT NOT NULL CHECK (btrim(name) <> ''),
    PRIMARY KEY (milestone_id, language_id)
);

ALTER TABLE item_progress ADD COLUMN IF NOT EXISTS milestone_id INTEGER REFERENCES milestones(id) ON DELETE SET NULL;

CREATE TABLE IF NOT EXISTS item_milestone_skips (
    item_id       UUID NOT NULL REFERENCES items(id) ON DELETE CASCADE,
    milestone_id  INTEGER NOT NULL REFERENCES milestones(id) ON DELETE CASCADE,
    skipped_by    UUID REFERENCES users(id) ON DELETE SET NULL,
    skipped_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (item_id, milestone_id)
);

ALTER TABLE system_state ADD COLUMN IF NOT EXISTS milestones_enabled BOOLEAN NOT NULL DEFAULT true;

-- Four milestones to start from, named in each documentation language that is Polish, English or
-- German, and in English for a default language that is none of these (so it always has a name).
DO $$
DECLARE
    m INTEGER;
    seed TEXT[][] := ARRAY[
        ARRAY['Ustalenia', 'Agreements', 'Abstimmung'],
        ARRAY['Model 3D', '3D model', '3D-Modell'],
        ARRAY['Rysunki 2D', '2D drawings', '2D-Zeichnungen'],
        ARRAY['Dokumentacja', 'Documentation', 'Dokumentation']];
BEGIN
    IF NOT EXISTS (SELECT 1 FROM milestones) THEN
        FOR i IN 1..array_length(seed, 1) LOOP
            INSERT INTO milestones (position) VALUES (i) RETURNING id INTO m;
            INSERT INTO milestone_texts (milestone_id, language_id, name)
            SELECT m, l.id, CASE l.code WHEN 'PL' THEN seed[i][1] WHEN 'DE' THEN seed[i][3] ELSE seed[i][2] END
            FROM project_languages l
            WHERE l.code IN ('PL', 'EN', 'DE') OR l.is_default;
        END LOOP;
    END IF;
END $$;

COMMIT;
