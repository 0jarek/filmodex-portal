-- KOLEKCJE „NA PODSTAWIE TEGO SAMEGO”

ALTER TABLE catalog.tmdb_limiter DROP CONSTRAINT tmdb_limiter_name_check;
ALTER TABLE catalog.tmdb_limiter ADD CONSTRAINT tmdb_limiter_name_check CHECK (name IN ('api', 'images', 'tvdb', 'mdblist', 'wikidata'));
INSERT INTO catalog.tmdb_limiter (name) VALUES ('wikidata');

-- Źródło jest wyłączone, dopóki nie włączy go główny administrator.
CREATE TABLE catalog.wikidata_settings (
    only_row        boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    enabled         boolean NOT NULL DEFAULT false,
    paused          boolean NOT NULL DEFAULT false,
    error           text,
    error_at        timestamptz,
    paused_until    timestamptz,
    failures        integer NOT NULL DEFAULT 0,
    last_failure_at timestamptz
);
INSERT INTO catalog.wikidata_settings DEFAULT VALUES;

-- Kiedy pytaliśmy, na podstawie czego jest tytuł z katalogu.
CREATE TABLE catalog.wikidata_checks (
    media_id      uuid PRIMARY KEY REFERENCES catalog.media ON DELETE CASCADE,
    -- Numery, o które pytaliśmy. Po ich zmianie pytamy od nowa.
    lookup        text NOT NULL,
    checked_at    timestamptz,
    next_check_at timestamptz NOT NULL DEFAULT now(),
    attempts      integer NOT NULL DEFAULT 0
);
CREATE INDEX wikidata_checks_next ON catalog.wikidata_checks (next_check_at);

-- Dzieło: książka, sztuka, komiks, film albo serial, na podstawie którego coś powstało.
CREATE TABLE catalog.works (
    work_id       integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    -- NULL: dzieło dodał moderator.
    wikidata      text UNIQUE CHECK (wikidata ~ '^Q[1-9][0-9]{0,11}$'),
    -- NULL, dopóki nie wiemy, co to jest, albo gdy to nic, z czego robimy kolekcję.
    kind          text CHECK (kind IN ('book', 'play', 'comic', 'film', 'series')),
    title_pl      text,
    title_en      text,
    author_pl     text,
    author_en     text,
    year          integer,
    attempts      integer NOT NULL DEFAULT 0,
    -- NULL: nie ma o co pytać.
    next_check_at timestamptz DEFAULT now(),
    checked_at    timestamptz,
    -- Lista była dłuższa, niż przyjmuje portal. Takiej nie pokazujemy, bo wyglądałaby na pełną.
    cut           boolean NOT NULL DEFAULT false,
    -- Zmiany moderatora. Mają pierwszeństwo i źródło ich nie rusza.
    own_title_pl  text,
    own_title_en  text,
    own_author    text,
    own_kind      text CHECK (own_kind IN ('book', 'play', 'comic', 'film', 'series')),
    hidden        boolean NOT NULL DEFAULT false,
    -- To samo dzieło zapisane drugi raz. Wskazuje zawsze to, które zostało.
    joined_to     integer REFERENCES catalog.works CHECK (joined_to <> work_id),
    -- Wylicza catalog.build_works: czy z tego dzieła jest kolekcja, zanim sprawdzimy, co jest w katalogu.
    shown         boolean NOT NULL DEFAULT false,
    search_name   text GENERATED ALWAYS AS (catalog.search_text(
        coalesce(title_pl, '') || ' ' || coalesce(title_en, '') || ' ' || coalesce(author_pl, '') || ' ' || coalesce(author_en, '') || ' ' || coalesce(own_title_pl, '') || ' ' || coalesce(own_title_en, '') || ' ' || coalesce(own_author, ''))) STORED
);
CREATE INDEX works_next ON catalog.works (next_check_at) WHERE next_check_at IS NOT NULL;
CREATE INDEX works_joined ON catalog.works (joined_to) WHERE joined_to IS NOT NULL;

-- Film albo serial z listy dzieła, także taki, którego nie ma w katalogu.
CREATE TABLE catalog.work_items (
    item_id  integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    wikidata text UNIQUE CHECK (wikidata ~ '^Q[1-9][0-9]{0,11}$'),
    -- Tytuł wskazany przez moderatora. Po scaleniu dwóch wpisów znajdą go numery.
    media_id uuid UNIQUE REFERENCES catalog.media ON DELETE SET NULL,
    type     text NOT NULL CHECK (type IN ('movie', 'series')),
    title_pl text,
    title_en text,
    year     integer,
    tmdb_id  integer CHECK (tmdb_id > 0),
    imdb_id  text CHECK (imdb_id ~ '^tt[0-9]{7,10}$'),
    CHECK (wikidata IS NULL OR media_id IS NULL)
);
CREATE INDEX work_items_tmdb ON catalog.work_items (tmdb_id) WHERE tmdb_id IS NOT NULL;
CREATE INDEX work_items_imdb ON catalog.work_items (imdb_id) WHERE imdb_id IS NOT NULL;

-- Co mówi źródło. Każde sprawdzenie zastępuje całą listę dzieła.
CREATE TABLE catalog.work_sources (
    work_id  integer NOT NULL REFERENCES catalog.works ON DELETE CASCADE,
    item_id  integer NOT NULL REFERENCES catalog.work_items ON DELETE CASCADE,
    -- To dzieło samo jest tym filmem albo serialem.
    original boolean NOT NULL DEFAULT false,
    -- Powstał wprost na podstawie tego dzieła, a nie innego filmu.
    direct   boolean NOT NULL DEFAULT true,
    PRIMARY KEY (work_id, item_id)
);
CREATE INDEX work_sources_item ON catalog.work_sources (item_id);

-- Co zdecydował moderator: dodał (true) albo ukrył (false).
CREATE TABLE catalog.work_choices (
    work_id integer NOT NULL REFERENCES catalog.works ON DELETE CASCADE,
    item_id integer NOT NULL REFERENCES catalog.work_items ON DELETE CASCADE,
    shown   boolean NOT NULL,
    PRIMARY KEY (work_id, item_id)
);
CREATE INDEX work_choices_item ON catalog.work_choices (item_id);

-- Wynik: co należy do dzieła po zmianach moderatora i połączeniu.
CREATE TABLE catalog.work_members (
    work_id  integer NOT NULL REFERENCES catalog.works ON DELETE CASCADE,
    item_id  integer NOT NULL REFERENCES catalog.work_items ON DELETE CASCADE,
    original boolean NOT NULL,
    direct   boolean NOT NULL,
    PRIMARY KEY (work_id, item_id)
);
CREATE INDEX work_members_item ON catalog.work_members (item_id);

-- Który tytuł z katalogu odpowiada pozycji. Gdy numery wskazują dwa różne tytuły, któryś jest zły i nie wierzymy żadnemu (broken).
-- gone: moderator ukrył ten tytuł w katalogu, więc nie pokazujemy go także tutaj.
CREATE VIEW catalog.work_media AS
SELECT i.item_id, f.* FROM catalog.work_items i CROSS JOIN LATERAL (
    SELECT (array_agg(x.media_id))[1] AS media_id, count(DISTINCT x.media_id) > 1 AS broken, coalesce(bool_or(m.hidden_at IS NOT NULL AND NOT m.away), false) AS gone, coalesce(bool_or(m.hidden_at IS NULL), false) AS here
    FROM (
        SELECT i.media_id WHERE i.media_id IS NOT NULL
        UNION ALL SELECT e.media_id FROM catalog.external_ids e WHERE i.media_id IS NULL AND e.type = i.type AND e.provider = 'tmdb' AND e.value = i.tmdb_id::text
        UNION ALL SELECT e.media_id FROM catalog.external_ids e WHERE i.media_id IS NULL AND e.type = i.type AND e.provider = 'imdb' AND e.value = i.imdb_id
        -- Numer, który portal sam ustalił dla tytułu z samym ID z IMDb.
        UNION ALL SELECT t.media_id FROM catalog.tmdb_titles t JOIN catalog.media o ON o.media_id = t.media_id AND o.type = i.type WHERE i.media_id IS NULL AND t.tmdb_id = i.tmdb_id
    ) x JOIN catalog.media m ON m.media_id = x.media_id
) f;

-- Dzieła z nazwą, bez połączonych i ukrytych. Kolekcja jest z tych, które mają shown.
CREATE VIEW catalog.known_works AS
SELECT work_id, coalesce(own_kind, kind, 'book') AS kind, coalesce(own_title_pl, title_pl, own_title_en, title_en) AS title_pl, coalesce(own_title_en, title_en, own_title_pl, title_pl) AS title_en,
    coalesce(own_author, author_pl, author_en) AS author_pl, coalesce(own_author, author_en, author_pl) AS author_en, year, search_name, shown
FROM catalog.works
WHERE NOT hidden AND joined_to IS NULL AND NOT cut AND (wikidata IS NULL OR coalesce(own_kind, kind) IS NOT NULL) AND coalesce(own_title_pl, own_title_en, title_pl, title_en) IS NOT NULL;

-- Tytuły dzieła, każdy raz. media_id jest puste, gdy tytułu nie ma w katalogu.
CREATE VIEW catalog.work_titles AS
SELECT DISTINCT ON (m.work_id, coalesce(f.media_id::text, i.item_id::text)) m.work_id, i.item_id, CASE WHEN f.here THEN f.media_id END AS media_id,
    i.type, i.title_pl, i.title_en, i.year, i.tmdb_id, i.imdb_id, m.original
FROM catalog.work_members m JOIN catalog.work_items i USING (item_id) JOIN catalog.work_media f USING (item_id)
WHERE NOT f.broken AND NOT f.gone
ORDER BY m.work_id, coalesce(f.media_id::text, i.item_id::text), m.original DESC, i.item_id;

-- Na podstawie czego jest tytuł z katalogu.
CREATE FUNCTION catalog.works_of(title uuid) RETURNS SETOF integer
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT DISTINCT m.work_id FROM catalog.work_members m JOIN catalog.work_media f USING (item_id) WHERE NOT f.broken AND m.item_id IN (
        SELECT item_id FROM catalog.work_items WHERE media_id = title
        UNION ALL SELECT i.item_id FROM catalog.external_ids e JOIN catalog.work_items i ON i.type = e.type AND i.tmdb_id = CASE WHEN e.value ~ '^[1-9][0-9]{0,8}$' THEN e.value::integer END WHERE e.media_id = title AND e.provider = 'tmdb'
        UNION ALL SELECT i.item_id FROM catalog.external_ids e JOIN catalog.work_items i ON i.type = e.type AND i.imdb_id = e.value WHERE e.media_id = title AND e.provider = 'imdb'
        UNION ALL SELECT i.item_id FROM catalog.tmdb_titles t JOIN catalog.media o ON o.media_id = t.media_id JOIN catalog.work_items i ON i.type = o.type AND i.tmdb_id = t.tmdb_id WHERE t.media_id = title);
$$;

GRANT SELECT ON catalog.known_works, catalog.work_titles, catalog.work_members TO filmodex_search;
GRANT EXECUTE ON FUNCTION catalog.works_of(uuid) TO filmodex_search, filmodex_catalog;

-- Przelicza podane dzieła i te, które mają z nimi wspólne tytuły. NULL: wszystkie.
CREATE FUNCTION catalog.build_works(changed integer[]) RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
    roots integer[];
    near integer[];
BEGIN
    PERFORM pg_advisory_xact_lock(7311592045);
    roots := ARRAY(SELECT work_id FROM catalog.works WHERE changed IS NULL OR work_id = ANY (changed)
        UNION SELECT joined_to FROM catalog.works WHERE joined_to IS NOT NULL AND work_id = ANY (changed));
    -- Sąsiadów sprawdzamy sprzed zmiany i po niej, bo mogli przestać być przykryci.
    near := ARRAY(SELECT DISTINCT b.work_id FROM catalog.work_members a JOIN catalog.work_members b USING (item_id) WHERE a.work_id = ANY (roots));
    DELETE FROM catalog.work_members WHERE work_id = ANY (roots);
    INSERT INTO catalog.work_members (work_id, item_id, original, direct)
    SELECT coalesce(w.joined_to, w.work_id), l.item_id, bool_or(l.original), bool_or(l.direct)
    FROM catalog.works w JOIN LATERAL (
        SELECT s.item_id, s.original, s.direct FROM catalog.work_sources s
        WHERE s.work_id = w.work_id AND NOT EXISTS (SELECT FROM catalog.work_choices c WHERE c.work_id = s.work_id AND c.item_id = s.item_id AND NOT c.shown)
        UNION ALL SELECT c.item_id, false, true FROM catalog.work_choices c WHERE c.work_id = w.work_id AND c.shown
    ) l ON true
    WHERE coalesce(w.joined_to, w.work_id) = ANY (roots) GROUP BY 1, 2;
    near := near || roots || ARRAY(SELECT DISTINCT b.work_id FROM catalog.work_members a JOIN catalog.work_members b USING (item_id) WHERE a.work_id = ANY (roots));

    WITH pairs AS MATERIALIZED (
        SELECT a.work_id, b.work_id AS other, count(*) AS common FROM catalog.work_members a JOIN catalog.work_members b USING (item_id)
        WHERE a.work_id = ANY (near) AND b.work_id <> a.work_id GROUP BY 1, 2
    ), sized AS MATERIALIZED (
        SELECT x.work_id, count(m.item_id) AS size, count(*) FILTER (WHERE m.direct AND NOT m.original) AS direct, coalesce(x.own_kind, x.kind, 'book') IN ('film', 'series') AS is_film, coalesce(x.year, 9999) AS year,
            NOT x.hidden AND x.joined_to IS NULL AND NOT x.cut AND coalesce(x.own_title_pl, x.own_title_en, x.title_pl, x.title_en) IS NOT NULL
                AND (x.wikidata IS NULL OR coalesce(x.own_kind, x.kind) IS NOT NULL) AS fits
        FROM catalog.works x LEFT JOIN catalog.work_members m USING (work_id)
        WHERE x.work_id = ANY (near) OR x.work_id IN (SELECT other FROM pairs) GROUP BY x.work_id
    ), covered AS (
        -- Wersje filmu, które w całości mieszczą się w innej kolekcji, byłyby jej powtórzeniem. Przy dwóch takich samych zostaje jedna:
        -- książka przed filmem, potem ta, z której tytuły powstały wprost, potem starsza.
        SELECT DISTINCT p.work_id FROM pairs p JOIN sized n ON n.work_id = p.work_id JOIN sized o ON o.work_id = p.other
        WHERE o.fits AND p.common = n.size AND (o.size > n.size AND n.is_film
            OR o.size = n.size AND (o.is_film, -o.direct, o.year, o.work_id) < (n.is_film, -n.direct, n.year, n.work_id))
    )
    UPDATE catalog.works w SET shown = n.fits AND n.size >= 2 AND NOT EXISTS (SELECT FROM covered c WHERE c.work_id = w.work_id)
    FROM sized n WHERE n.work_id = w.work_id AND w.work_id = ANY (near);
END
$$;

-- Zapisuje odpowiedź źródła o jednym dziele. Lista zawsze zastępuje poprzednią, więc to, co usunięto w Wikidacie, znika i tutaj.
-- items: wikidata, type, titlePl, titleEn, year, tmdb, imdb, original, direct.
CREATE FUNCTION catalog.save_work(saved integer, work jsonb, items jsonb, was_cut boolean) RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
    UPDATE catalog.works SET kind = work->>'kind', title_pl = work->>'titlePl', title_en = work->>'titleEn', author_pl = work->>'authorPl', author_en = work->>'authorEn', year = (work->>'year')::integer,
        cut = was_cut, attempts = 0, checked_at = now(), next_check_at = now() + interval '55 days' + random() * interval '10 days'
    WHERE work_id = saved;
    INSERT INTO catalog.work_items AS i (wikidata, type, title_pl, title_en, year, tmdb_id, imdb_id)
    SELECT n.wikidata, n.type, n."titlePl", n."titleEn", n.year, n.tmdb, n.imdb
    FROM jsonb_to_recordset(items) AS n (wikidata text, type text, "titlePl" text, "titleEn" text, year integer, tmdb integer, imdb text) ORDER BY n.wikidata
    ON CONFLICT (wikidata) DO UPDATE SET type = excluded.type, title_pl = excluded.title_pl, title_en = excluded.title_en, year = excluded.year, tmdb_id = excluded.tmdb_id, imdb_id = excluded.imdb_id;
    DELETE FROM catalog.work_sources WHERE work_id = saved;
    INSERT INTO catalog.work_sources (work_id, item_id, original, direct)
    SELECT saved, i.item_id, n.original, n.direct FROM jsonb_to_recordset(items) AS n (wikidata text, original boolean, direct boolean) JOIN catalog.work_items i USING (wikidata);
    PERFORM catalog.build_works(ARRAY[saved]);
END
$$;

-- Porządki: dzieło, z którego nic już nie ma w katalogu, znika, tak samo jak pozycja bez dzieła. Zmian moderatora nie ruszamy.
CREATE FUNCTION catalog.tidy_works() RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
    DELETE FROM catalog.works w WHERE w.kind IS NOT NULL AND w.checked_at < now() - interval '1 day' AND NOT w.hidden AND w.joined_to IS NULL
        AND w.own_title_pl IS NULL AND w.own_title_en IS NULL AND w.own_author IS NULL AND w.own_kind IS NULL
        AND NOT EXISTS (SELECT FROM catalog.works j WHERE j.joined_to = w.work_id) AND NOT EXISTS (SELECT FROM catalog.work_choices c WHERE c.work_id = w.work_id)
        AND NOT EXISTS (SELECT FROM catalog.work_sources s JOIN catalog.work_media m USING (item_id) WHERE s.work_id = w.work_id AND m.media_id IS NOT NULL);
    DELETE FROM catalog.work_items i WHERE NOT EXISTS (SELECT FROM catalog.work_sources s WHERE s.item_id = i.item_id) AND NOT EXISTS (SELECT FROM catalog.work_choices c WHERE c.item_id = i.item_id)
        AND NOT EXISTS (SELECT FROM catalog.work_members m WHERE m.item_id = i.item_id);
END
$$;

GRANT EXECUTE ON FUNCTION catalog.build_works(integer[]), catalog.save_work(integer, jsonb, jsonb, boolean), catalog.tidy_works() TO filmodex_catalog;
