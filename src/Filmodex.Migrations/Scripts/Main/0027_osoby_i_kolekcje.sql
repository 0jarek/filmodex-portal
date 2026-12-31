-- Obsada, osoby, kolekcje i zwiastuny z TMDB. Widoki pokazują je tylko wtedy, gdy TMDB jest włączone, tytuł ma nadal to samo ID,
-- a dane nie są starsze niż 180 dni. Dzięki temu znikają razem z resztą danych stamtąd.

-- Numer filmu w TMDB, także gdy znaleźliśmy go po ID z IMDb. Po nim rozpoznajemy części kolekcji.
ALTER TABLE catalog.vod_checks ADD COLUMN tmdb_id integer;
CREATE INDEX vod_checks_collection ON catalog.vod_checks (collection_id) WHERE collection_id IS NOT NULL;

CREATE VIEW catalog.tmdb_titles AS
SELECT c.media_id, c.tmdb_id, c.collection_id, c.collection_name
FROM catalog.vod_checks c JOIN catalog.tmdb_lookups i ON i.media_id = c.media_id AND i.lookup = c.lookup
WHERE c.found AND c.checked_at > now() - interval '180 days' AND (SELECT enabled FROM catalog.vod_settings LIMIT 1);

-- Osoby z obsady i reżyserii. Dwie osoby o tym samym nazwisku mają różne numery.
CREATE TABLE catalog.persons (
    person_id    integer PRIMARY KEY CHECK (person_id > 0),
    name         text NOT NULL,
    -- Zawód według TMDB, np. "Acting".
    department   text,
    profile_path text CHECK (profile_path ~ '^/[A-Za-z0-9]{1,64}\.(jpg|png)$' AND profile_path !~ '\n'),
    search_name  text GENERATED ALWAYS AS (catalog.search_text(name)) STORED
);
CREATE INDEX persons_search_name ON catalog.persons (search_name);

CREATE TABLE catalog.title_credits (
    media_id   uuid NOT NULL REFERENCES catalog.vod_checks ON DELETE CASCADE,
    person_id  integer NOT NULL REFERENCES catalog.persons ON DELETE CASCADE,
    role       text NOT NULL CHECK (role IN ('actor', 'director')),
    position   integer NOT NULL,
    -- Kogo gra.
    character  text,
    PRIMARY KEY (media_id, role, person_id)
);
CREATE INDEX title_credits_person ON catalog.title_credits (person_id);

-- Opis i zdjęcie. Wiersz powstaje dopiero wtedy, gdy ktoś otworzy stronę osoby.
-- Ta sama obsada w jednym wierszu, w postaci takiej jak w media_details. Dzięki temu szukanie korzysta z indeksu.
CREATE TABLE catalog.title_people (
    media_id          uuid PRIMARY KEY REFERENCES catalog.vod_checks ON DELETE CASCADE,
    people            jsonb NOT NULL,
    search_people     text GENERATED ALWAYS AS (catalog.people_text(people)) STORED,
    search_characters text GENERATED ALWAYS AS (catalog.characters_text(people)) STORED
);
-- Bez fastupdate: zapisów jest najwyżej kilka na sekundę, a lista oczekujących spowalniała szukanie nawet czterokrotnie.
CREATE INDEX title_people_search ON catalog.title_people USING gin (
    search_people catalog.gin_trgm_ops, replace(search_people, ' ', '') catalog.gin_trgm_ops, search_characters catalog.gin_trgm_ops) WITH (fastupdate = off);
CREATE VIEW catalog.searched_people AS
SELECT media_id, people, search_people, search_characters FROM catalog.media_details
UNION ALL SELECT media_id, p.people, p.search_people, p.search_characters FROM catalog.title_people p JOIN catalog.tmdb_titles USING (media_id);

CREATE TABLE catalog.person_details (
    person_id     integer PRIMARY KEY REFERENCES catalog.persons ON DELETE CASCADE,
    -- Ktoś czeka na dane. NULL, gdy nie ma o co pytać.
    wanted_at     timestamptz,
    next_try_at   timestamptz NOT NULL DEFAULT now(),
    attempts      integer NOT NULL DEFAULT 0,
    checked_at    timestamptz,
    birthday      date,
    deathday      date,
    birthplace    text,
    biography_pl  text,
    biography_en  text,
    photo         bytea,
    photo_path    text,
    photo_at      timestamptz,
    -- Kiedy pobrać zdjęcie. NULL, gdy jest aktualne albo go nie ma.
    photo_next_at timestamptz,
    photo_tries   integer NOT NULL DEFAULT 0,
    CHECK ((photo IS NULL) = (photo_at IS NULL))
);
ALTER TABLE catalog.person_details ALTER COLUMN photo SET STORAGE EXTERNAL;
CREATE INDEX person_details_wanted ON catalog.person_details (wanted_at) WHERE wanted_at IS NOT NULL;
CREATE INDEX person_details_photo ON catalog.person_details (photo_next_at) WHERE photo_next_at IS NOT NULL;

CREATE VIEW catalog.credits AS
SELECT t.media_id, t.person_id, p.name, t.role, t.position, t.character
FROM catalog.title_credits t JOIN catalog.persons p USING (person_id) JOIN catalog.tmdb_titles v USING (media_id);

CREATE VIEW catalog.people AS
SELECT p.person_id, p.name, p.department, p.profile_path IS NOT NULL AS has_photo, d.wanted_at IS NOT NULL OR d.photo_next_at IS NOT NULL AS waiting,
    d.checked_at, d.birthday, d.deathday, d.birthplace, d.biography_pl, d.biography_en, d.photo_at, p.search_name
FROM catalog.persons p
LEFT JOIN (
    SELECT person_id, wanted_at, photo_next_at, fresh.* FROM catalog.person_details x
    LEFT JOIN LATERAL (SELECT x.checked_at, x.birthday, x.deathday, x.birthplace, x.biography_pl, x.biography_en,
        CASE WHEN x.photo_at > now() - interval '180 days' THEN x.photo_at END AS photo_at
        WHERE x.checked_at > now() - interval '180 days') fresh ON true
) d USING (person_id)
WHERE (SELECT enabled FROM catalog.vod_settings LIMIT 1);

CREATE VIEW catalog.person_photos AS
SELECT person_id, photo AS data FROM catalog.person_details
WHERE photo_at > now() - interval '180 days' AND (SELECT enabled FROM catalog.vod_settings LIMIT 1);

-- Kolekcje. O listę części pytamy raz, a potem mniej więcej co dwa miesiące.
CREATE TABLE catalog.film_collections (
    collection_id integer PRIMARY KEY CHECK (collection_id > 0),
    name_pl       text,
    name_en       text,
    attempts      integer NOT NULL DEFAULT 0,
    next_check_at timestamptz NOT NULL DEFAULT now(),
    checked_at    timestamptz
);
CREATE INDEX film_collections_next ON catalog.film_collections (next_check_at);

CREATE TABLE catalog.collection_parts (
    collection_id integer NOT NULL REFERENCES catalog.film_collections ON DELETE CASCADE,
    tmdb_id       integer NOT NULL,
    position      integer NOT NULL,
    title_pl      text,
    title_en      text,
    -- NULL, gdy data premiery nie jest jeszcze znana.
    released      date,
    PRIMARY KEY (collection_id, tmdb_id)
);

-- Znane już kolekcje rozkładamy na tydzień, tak jak odświeżanie tytułów.
INSERT INTO catalog.film_collections (collection_id, next_check_at)
SELECT collection_id, now() + interval '2 minutes' + random() * interval '7 days' FROM (SELECT DISTINCT collection_id FROM catalog.vod_checks WHERE collection_id > 0) known;

CREATE OR REPLACE VIEW catalog.collections AS
SELECT c.media_id, c.collection_name AS name, c.search_collection, c.collection_id
FROM catalog.vod_checks c JOIN catalog.tmdb_titles t ON t.media_id = c.media_id
WHERE c.collection_name IS NOT NULL;

-- Każda część każdej kolekcji, z której coś jest w katalogu. Bez media_id: tej części w katalogu nie ma.
-- Tytuł, którego lista jeszcze nie obejmuje, też jest częścią, dlatego złączenie jest pełne.
CREATE VIEW catalog.collection_titles AS
WITH titles AS MATERIALIZED (
    SELECT DISTINCT ON (t.collection_id, number.tmdb_id) t.collection_id, t.collection_name, m.media_id, m.year, number.tmdb_id
    FROM catalog.tmdb_titles t JOIN catalog.media m ON m.media_id = t.media_id AND m.hidden_at IS NULL AND m.type = 'movie'
    LEFT JOIN catalog.external_ids e ON e.media_id = m.media_id AND e.provider = 'tmdb'
    CROSS JOIN LATERAL (SELECT coalesce(t.tmdb_id, CASE WHEN e.value ~ '^[0-9]{1,9}$' THEN e.value::integer END, -abs(hashtext(m.media_id::text))) AS tmdb_id) number
    WHERE t.collection_id IS NOT NULL
    ORDER BY t.collection_id, number.tmdb_id, m.media_id
), parts AS (
    SELECT p.* FROM catalog.collection_parts p JOIN catalog.film_collections c USING (collection_id)
    WHERE c.checked_at > now() - interval '180 days' AND p.collection_id IN (SELECT collection_id FROM titles)
)
SELECT coalesce(p.collection_id, t.collection_id) AS collection_id, coalesce(p.tmdb_id, t.tmdb_id) AS tmdb_id, t.media_id, p.position, p.title_pl, p.title_en,
    p.released, coalesce(extract(year FROM p.released)::integer, t.year) AS year,
    -- Zapowiedziana część nie liczy się jako brakująca. Datę sprawdzamy przy odczycie, więc premiera nie czeka na odświeżenie.
    p.collection_id IS NOT NULL AND (p.released IS NULL OR p.released > current_date) AS announced,
    t.collection_name
FROM parts p FULL JOIN titles t ON t.collection_id = p.collection_id AND t.tmdb_id = p.tmdb_id;

CREATE VIEW catalog.collection_names AS
SELECT collection_id, name_pl, name_en, checked_at IS NOT NULL AND checked_at > now() - interval '180 days' AS ready FROM catalog.film_collections;

-- Dla każdego języka najlepszy zwiastun oficjalny i najlepszy pozostały. Adres portal składa sam ze znanego serwisu i sprawdzonego numeru.
CREATE TABLE catalog.trailers (
    media_id uuid NOT NULL REFERENCES catalog.vod_checks ON DELETE CASCADE,
    language text NOT NULL,
    official boolean NOT NULL,
    service  text NOT NULL,
    key      text NOT NULL,
    PRIMARY KEY (media_id, language, official),
    CHECK (CASE service WHEN 'youtube' THEN key ~ '^[A-Za-z0-9_-]{6,20}$' WHEN 'vimeo' THEN key ~ '^[0-9]{5,12}$' ELSE false END AND key !~ '\n')
);
INSERT INTO catalog.trailers (media_id, language, official, service, key)
SELECT media_id, 'en', false, 'youtube', trailer_key FROM catalog.vod_checks WHERE trailer_key ~ '^[A-Za-z0-9_-]{6,20}$';
ALTER TABLE catalog.vod_checks DROP COLUMN trailer_key;
CREATE VIEW catalog.title_trailers AS SELECT t.* FROM catalog.trailers t JOIN catalog.tmdb_titles USING (media_id);

GRANT SELECT ON catalog.searched_people, catalog.credits, catalog.people, catalog.person_photos, catalog.collection_titles, catalog.collection_names, catalog.title_trailers TO filmodex_search;
