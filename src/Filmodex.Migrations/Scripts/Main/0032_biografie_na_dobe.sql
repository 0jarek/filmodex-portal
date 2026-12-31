-- Biografia osoby zostaje w bazie najwyżej dobę. Ma własną tabelę, bo jej treści nie ma w kopiach zapasowych:
-- pomijają ją DumpTools.cs i scripts/backup.sh. Zmiana nazwy tabeli wymaga zmiany w obu miejscach.
-- Wiersz bez tekstu znaczy, że TMDB nie ma biografii. O to też nie pytamy ponownie przez dobę.
CREATE TABLE catalog.person_biographies (
    person_id  integer PRIMARY KEY REFERENCES catalog.persons ON DELETE CASCADE,
    fetched_at timestamptz NOT NULL,
    text_pl    text,
    text_en    text
);
CREATE INDEX person_biographies_fetched ON catalog.person_biographies (fetched_at);

INSERT INTO catalog.person_biographies (person_id, fetched_at, text_pl, text_en)
SELECT person_id, checked_at, biography_pl, biography_en FROM catalog.person_details WHERE checked_at > now() - interval '1 day';

DROP VIEW catalog.people;
-- Samo usunięcie kolumny zostawia jej treść w plikach bazy, dlatego najpierw ją czyścimy.
UPDATE catalog.person_details SET biography_pl = NULL, biography_en = NULL WHERE biography_pl IS NOT NULL OR biography_en IS NOT NULL;
ALTER TABLE catalog.person_details DROP COLUMN biography_pl, DROP COLUMN biography_en;

-- Jak dotąd, ale biografia ma własny termin, a przy wstrzymanych pytaniach strona na nic nie czeka.
CREATE VIEW catalog.people AS
SELECT p.person_id, p.name, p.department, p.profile_path IS NOT NULL AS has_photo,
    (d.wanted_at IS NOT NULL OR d.photo_next_at IS NOT NULL) AND NOT (SELECT paused FROM catalog.vod_settings LIMIT 1) AS waiting,
    d.checked_at, d.birthday, d.deathday, d.birthplace, b.text_pl AS biography_pl, b.text_en AS biography_en, b.fetched_at AS biography_at, d.photo_at, p.search_name
FROM catalog.persons p
LEFT JOIN (
    SELECT person_id, wanted_at, photo_next_at, fresh.* FROM catalog.person_details x
    LEFT JOIN LATERAL (SELECT x.checked_at, x.birthday, x.deathday, x.birthplace,
        CASE WHEN x.photo_at > now() - interval '180 days' THEN x.photo_at END AS photo_at
        WHERE x.checked_at > now() - interval '180 days') fresh ON true
) d USING (person_id)
LEFT JOIN catalog.person_biographies b ON b.person_id = p.person_id AND b.fetched_at > now() - interval '1 day'
WHERE (SELECT enabled FROM catalog.vod_settings LIMIT 1);
GRANT SELECT ON catalog.people TO filmodex_search;
