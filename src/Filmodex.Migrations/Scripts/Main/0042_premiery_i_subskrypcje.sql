-- PREMIERY Z KIN I PLATFORM ORAZ SUBSKRYPCJE

-- NAZWY SERWISÓW

-- Jeden klucz dla odmian tego samego serwisu: „Netflix” i „Netflix Standard with Ads” to netflix, a „Max” to dawna nazwa HBO Max.
-- Kanał w cudzym sklepie, np. „HBO Max Amazon Channel”, ma własny klucz, bo to osobna subskrypcja.
CREATE FUNCTION catalog.service_key(name text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
RETURN (SELECT CASE x WHEN 'max' THEN 'hbo max' WHEN 'max amazon channel' THEN 'hbo max amazon channel' WHEN 'amazon prime video' THEN 'prime video' WHEN 'amazon prime' THEN 'prime video' ELSE x END
    FROM (SELECT trim(regexp_replace(regexp_replace(catalog.search_text(name), ' (standard |basic |free )?with ads$', ''), '^(disney|paramount|apple tv|canal|discovery) plus\M', '\1')) AS x) t);
GRANT EXECUTE ON FUNCTION catalog.service_key(text) TO filmodex_catalog, filmodex_search;

ALTER TABLE catalog.vod_offers
    ADD COLUMN service text GENERATED ALWAYS AS (catalog.service_key(name)) STORED,
    -- Od kiedy portal widzi tę ofertę. '-infinity': była już przy pierwszym sprawdzeniu, więc nie jest nowością.
    ADD COLUMN since timestamptz NOT NULL DEFAULT '-infinity';
CREATE INDEX vod_offers_service ON catalog.vod_offers (service, kind);

-- Serwisy z abonamentem w kraju z ustawień, najczęstsze z największą liczbą tytułów. Nazwa grupy to najkrótsza z odmian.
CREATE VIEW catalog.services AS
SELECT o.service, (array_agg(o.name ORDER BY length(o.name), o.name))[1] AS name, (array_agg(o.logo ORDER BY length(o.name), o.name) FILTER (WHERE o.logo IS NOT NULL))[1] AS logo,
    array_agg(DISTINCT o.name) AS names, count(DISTINCT o.media_id)::integer AS titles
FROM catalog.vod_offers o JOIN catalog.vod v ON v.media_id = o.media_id AND v.status = 'available'
WHERE o.kind = 'flatrate' AND o.service <> '' GROUP BY o.service;
GRANT SELECT ON catalog.services TO filmodex_search;
GRANT SELECT (country) ON catalog.vod_settings TO filmodex_search;

-- USTAWIENIA

CREATE TABLE catalog.premiere_settings (
    only_row     boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    enabled      boolean NOT NULL DEFAULT true,
    -- Kraje premier. NULL: ten sam co przy VOD.
    countries    text[] CHECK (cardinality(countries) BETWEEN 1 AND 10),
    -- Ile miesięcy naprzód.
    months       integer NOT NULL DEFAULT 6 CHECK (months BETWEEN 1 AND 12),
    -- Najwięcej nowych filmów i seriali z jednego miesiąca, według popularności w TMDB.
    movie_limit  integer NOT NULL DEFAULT 40 CHECK (movie_limit BETWEEN 0 AND 100),
    series_limit integer NOT NULL DEFAULT 30 CHECK (series_limit BETWEEN 0 AND 100)
);
INSERT INTO catalog.premiere_settings DEFAULT VALUES;

-- Platformy, na których szukamy seriali. Numery sieci sprawdzone na stronach themoviedb.org/network/<numer> w grudniu 2026.
CREATE TABLE catalog.platforms (
    platform_id text PRIMARY KEY,
    name        text NOT NULL,
    networks    integer[] NOT NULL,
    enabled     boolean NOT NULL DEFAULT false,
    position    integer NOT NULL
);
INSERT INTO catalog.platforms VALUES ('netflix', 'Netflix', '{213}', true, 1), ('hbo', 'HBO, HBO Max', '{49,3186}', false, 2), ('prime', 'Prime Video', '{1024}', false, 3),
    ('disney', 'Disney+', '{2739}', false, 4), ('apple', 'Apple TV', '{2552}', false, 5), ('paramount', 'Paramount+', '{4330}', false, 6);

-- Kraje, których premiery pokazujemy. LIMIT mówi bazie, że to jeden wiersz. Bez niego przy nowych tabelach spodziewała się setek i każde złączenie było sto razy wolniejsze.
CREATE VIEW catalog.premiere_places AS
SELECT coalesce(s.countries, ARRAY[v.country]) AS places, v.country AS home FROM catalog.premiere_settings s CROSS JOIN catalog.vod_settings v LIMIT 1;
GRANT SELECT ON catalog.premiere_places TO filmodex_search;

-- DATY

-- Wszystkie znane wydania filmu: najwcześniejsze każdego rodzaju w każdym kraju i najbliższe wznowienie. Dzięki temu zmiana krajów nie wymaga ani jednego zapytania.
-- Pola: country, kind (cinema, digital, tv, physical albo primary, czyli data ze strony filmu), day, month, year, service, again.
CREATE TABLE catalog.releases (
    media_id uuid PRIMARY KEY REFERENCES catalog.vod_checks ON DELETE CASCADE,
    data     jsonb NOT NULL
);

ALTER TABLE catalog.premieres
    -- premiere: pierwszy raz w tym kraju albo na świecie. later: później, np. VOD po kinie. again: wznowienie. unsure: nie wiadomo, co było pierwsze.
    ADD COLUMN role    text NOT NULL DEFAULT 'unsure' CHECK (role IN ('premiere', 'later', 'again', 'unsure')),
    -- Platforma, tylko gdy podało ją źródło.
    ADD COLUMN service text,
    -- 1: wznowienie w tym samym kraju i w ten sam sposób. Osobny wiersz, bo pierwsza data zostaje.
    ADD COLUMN wave    integer NOT NULL DEFAULT 0 CHECK (wave BETWEEN 0 AND 1),
    ADD COLUMN place   text NOT NULL GENERATED ALWAYS AS (coalesce(country, '')) STORED,
    DROP CONSTRAINT premieres_pkey,
    ADD PRIMARY KEY (media_id, kind, place, wave, season, episode);
COMMENT ON COLUMN catalog.premieres.country IS 'NULL: najwcześniejsza data na świecie. Przy odcinkach zawsze NULL.';

-- Sieci, które nadają serial.
CREATE TABLE catalog.title_networks (
    media_id uuid NOT NULL REFERENCES catalog.vod_checks ON DELETE CASCADE,
    name     text NOT NULL,
    service  text GENERATED ALWAYS AS (catalog.service_key(name)) STORED,
    position integer NOT NULL,
    PRIMARY KEY (media_id, name)
);
GRANT SELECT ON catalog.title_networks TO filmodex_search;

-- Jedyne miejsce z definicją premiery filmu.
-- Pierwsze wydanie w kraju to premiera, a każde późniejsze to „later”. Wydanie ponad 3 lata po pierwszym na świecie to wznowienie, choćby TMDB nie znało
-- wcześniejszego w tym kraju, bo przy starych filmach zwykle go nie ma. Między 12 miesiącami a 3 latami to premiera tylko dlatego, że TMDB zna listę wydań
-- i nie ma na niej wcześniejszego w tym kraju. Płyta liczy się jako wcześniejsze wydanie, ale sama nie jest premierą. Festiwale odrzuca worker.
CREATE FUNCTION catalog.place_releases(data jsonb, places text[]) RETURNS TABLE (kind text, country text, wave integer, day date, month integer, year integer, role text, service text)
LANGUAGE sql STABLE SET search_path = ''
AS $$
    WITH r AS MATERIALIZED (
        SELECT x.*, coalesce(x.day, make_date(x.year, coalesce(x.month, 1), 1)) AS start
        FROM jsonb_to_recordset(data) x(country text, kind text, day date, month integer, year integer, service text, again boolean)
    ), origin AS (
        SELECT min(r.start) FILTER (WHERE r.kind <> 'primary') AS world, min(r.start) AS oldest FROM r
    ), here AS (
        SELECT r.*, first_value(r.start) OVER w AS first, first_value(r.day) OVER w IS NULL AS vague, row_number() OVER (PARTITION BY r.country, r.kind ORDER BY r.start, r.day NULLS FIRST) - 1 AS wave
        FROM r WHERE r.kind <> 'primary' AND r.country = ANY (places) WINDOW w AS (PARTITION BY r.country ORDER BY r.start, r.day NULLS FIRST)
    ), world AS (
        SELECT DISTINCT ON (r.kind) r.* FROM r WHERE r.kind IN ('cinema', 'digital', 'tv') ORDER BY r.kind, r.start, r.day NULLS LAST, r.service NULLS LAST, r.country
    )
    SELECT h.kind, h.country, h.wave::integer, h.day, h.month, h.year,
        CASE WHEN h.wave > 0 THEN 'again' WHEN h.day IS NULL OR h.vague AND extract(year FROM h.first) = h.year THEN 'unsure' WHEN h.start > h.first THEN 'later'
            WHEN h.again OR h.start > o.oldest + 1095 THEN 'again' ELSE 'premiere' END, h.service
    FROM here h CROSS JOIN origin o WHERE h.kind <> 'physical' AND h.wave < 2
    UNION ALL
    SELECT w.kind, NULL, 0, w.day, w.month, w.year,
        CASE WHEN w.day IS NULL THEN 'unsure' WHEN w.start > o.world THEN 'later' WHEN w.again OR w.start > o.oldest + 1095 THEN 'again' ELSE 'premiere' END, w.service
    FROM world w CROSS JOIN origin o
    UNION ALL
    SELECT 'release', NULL, 0, r.day, r.month, r.year, 'unsure', NULL FROM r WHERE r.kind = 'primary' AND NOT EXISTS (SELECT FROM world)
$$;

-- Układa daty filmu od nowa. NULL: wszystkich filmów, po zmianie krajów. Kraj VOD jest zawsze, bo z niego korzysta śledzenie.
CREATE FUNCTION catalog.place_premieres(title uuid) RETURNS void
LANGUAGE sql SET search_path = ''
AS $$
    DELETE FROM catalog.premieres p USING catalog.releases r WHERE r.media_id = p.media_id AND p.kind <> 'air' AND (title IS NULL OR p.media_id = title);
    INSERT INTO catalog.premieres (media_id, kind, country, wave, day, month, year, role, service)
    SELECT r.media_id, x.kind, x.country, x.wave, x.day, x.month, x.year, x.role, x.service
    FROM catalog.releases r CROSS JOIN catalog.premiere_places s CROSS JOIN LATERAL catalog.place_releases(r.data, s.places || s.home) x WHERE title IS NULL OR r.media_id = title;
$$;

CREATE FUNCTION catalog.places_changed() RETURNS trigger
LANGUAGE plpgsql SET search_path = ''
AS $$ BEGIN PERFORM catalog.place_premieres(NULL); RETURN NULL; END $$;
CREATE TRIGGER places_changed AFTER UPDATE OF countries ON catalog.premiere_settings FOR EACH ROW WHEN (OLD.countries IS DISTINCT FROM NEW.countries) EXECUTE FUNCTION catalog.places_changed();
CREATE TRIGGER home_changed AFTER UPDATE OF country ON catalog.vod_settings FOR EACH ROW WHEN (OLD.country IS DISTINCT FROM NEW.country) EXECUTE FUNCTION catalog.places_changed();

-- Daty, które nie zależą od kraju: odcinki, części kolekcji i zapowiedzi. Lista odcinków z TVDB ma pierwszeństwo przed TMDB.
-- Oba źródła mogą numerować odcinki inaczej, więc data z TMDB tuż obok daty z TVDB to ten sam odcinek.
CREATE VIEW catalog.other_dates AS
SELECT p.media_id, p.kind, p.country, p.season, p.episode, p.day, p.month, p.year, 'tmdb' AS source
FROM catalog.premieres p
CROSS JOIN LATERAL (SELECT FROM catalog.tmdb_titles x WHERE x.media_id = p.media_id OFFSET 0) t
WHERE p.kind = 'air' AND NOT EXISTS (
    SELECT FROM catalog.known_episodes k WHERE k.media_id = p.media_id AND k.season_number > 0 AND k.air_date IS NOT NULL
        AND (k.season_number = p.season AND k.episode_number = p.episode OR k.air_date BETWEEN p.day - 3 AND p.day + 3))
UNION ALL
SELECT k.media_id, 'air', NULL, k.season_number, k.episode_number, k.air_date, extract(month FROM k.air_date)::integer, extract(year FROM k.air_date)::integer, 'tvdb'
FROM catalog.known_episodes k WHERE k.season_number > 0 AND k.air_date IS NOT NULL
UNION ALL
-- Część kolekcji, o którą portal jeszcze osobno nie pytał, ma datę z listy części.
SELECT m.media_id, 'release', NULL, 0, 0, m.released, extract(month FROM m.released)::integer, extract(year FROM m.released)::integer, 'tmdb'
FROM catalog.media m WHERE m.from_tmdb AND m.type = 'movie' AND m.released IS NOT NULL
    AND NOT EXISTS (SELECT FROM catalog.premieres p JOIN catalog.tmdb_titles USING (media_id) WHERE p.media_id = m.media_id OFFSET 0)
UNION ALL
-- Zapowiedź, o której wiemy tylko, z którego jest roku.
-- OFFSET 0: baza ma sprawdzać tytuł po tytule. Sama porównywała każdą zapowiedź z każdą datą, przez co kalendarz otwierał się 2 sekundy.
SELECT m.media_id, 'release', NULL, 0, 0, NULL, NULL, m.year, 'portal'
FROM catalog.media m WHERE m.is_announcement AND m.year >= extract(year FROM now()) AND NOT (m.from_tmdb AND m.released IS NOT NULL)
    AND NOT EXISTS (SELECT FROM catalog.premieres p JOIN catalog.tmdb_titles USING (media_id) WHERE p.media_id = m.media_id OFFSET 0);

-- Daty dla jednej osoby, która na coś czeka: śledzenie, powiadomienia i kalendarz w telefonie. Każdy rodzaj raz, z kraju VOD, a bez niego ze świata.
CREATE OR REPLACE VIEW catalog.premiere_dates AS
SELECT p.media_id, p.kind, p.country, p.season, p.episode, p.day, p.month, p.year, 'tmdb' AS source
FROM catalog.premieres p
-- OFFSET 0: baza ma zacząć od dat z wybranego okresu, a dopiero potem sprawdzić tytuły. Sama wybierała odwrotnie, 10 razy wolniej.
CROSS JOIN LATERAL (SELECT FROM catalog.tmdb_titles x WHERE x.media_id = p.media_id OFFSET 0) t
WHERE p.kind <> 'air' AND p.wave = 0 AND (p.country = (SELECT home FROM catalog.premiere_places) OR p.country IS NULL AND NOT EXISTS (
    SELECT FROM catalog.premieres h WHERE h.media_id = p.media_id AND h.kind = p.kind AND h.country = (SELECT home FROM catalog.premiere_places)))
UNION ALL
SELECT * FROM catalog.other_dates;

-- Daty kalendarza i strony tytułu: świat i wszystkie wybrane kraje, każda ze swoją rolą. episode: odcinek, który nie zaczyna sezonu.
CREATE VIEW catalog.calendar_dates AS
SELECT p.media_id, p.kind, p.country, p.season, p.episode, p.day, p.month, p.year, 'tmdb' AS source, p.role, p.service
FROM catalog.premieres p
CROSS JOIN LATERAL (SELECT FROM catalog.tmdb_titles x WHERE x.media_id = p.media_id OFFSET 0) t
WHERE p.kind <> 'air' AND (p.country = ANY ((SELECT places FROM catalog.premiere_places)::text[])
    -- Późniejsze wydanie na świecie nic nie mówi, gdy znamy je dla wybranego kraju.
    OR p.country IS NULL AND (p.role <> 'later' OR NOT EXISTS (
        SELECT FROM catalog.premieres h WHERE h.media_id = p.media_id AND h.kind = p.kind AND h.country = ANY ((SELECT places FROM catalog.premiere_places)::text[]))))
UNION ALL
SELECT d.*, CASE WHEN d.kind <> 'air' THEN 'unsure' WHEN d.episode = 1 THEN 'premiere' ELSE 'episode' END, NULL FROM catalog.other_dates d;
GRANT SELECT ON catalog.calendar_dates TO filmodex_search;

-- Kraje, dla których portal zna jakąkolwiek datę tytułu.
CREATE VIEW catalog.dated_places AS SELECT DISTINCT p.media_id, p.country FROM catalog.premieres p WHERE p.country IS NOT NULL;
GRANT SELECT ON catalog.dated_places TO filmodex_search;

-- TYTUŁY Z WYSZUKIWANIA PREMIER

ALTER TABLE catalog.media DROP CONSTRAINT media_added_by_check, ADD CONSTRAINT media_added_by_check CHECK (added_by IN ('request', 'collection', 'premiere'));

-- Jedno pytanie do TMDB: world, cinema:PL, digital:PL, air:213 albo new:213, osobno dla każdego miesiąca kalendarza.
CREATE TABLE catalog.premiere_searches (
    search     text NOT NULL,
    month      date NOT NULL CHECK (extract(day FROM month) = 1),
    next_at    timestamptz NOT NULL DEFAULT now(),
    attempts   integer NOT NULL DEFAULT 0,
    checked_at timestamptz,
    PRIMARY KEY (search, month)
);
-- Co było w ostatniej odpowiedzi. Wycofany albo przesunięty tytuł znika stąd przy następnej.
CREATE TABLE catalog.found_titles (
    search     text NOT NULL,
    month      date NOT NULL,
    type       text NOT NULL CHECK (type IN ('movie', 'series')),
    tmdb_id    integer NOT NULL CHECK (tmdb_id > 0),
    day        date,
    popularity double precision NOT NULL,
    PRIMARY KEY (search, month, type, tmdb_id),
    FOREIGN KEY (search, month) REFERENCES catalog.premiere_searches ON DELETE CASCADE
);
-- Układa listę pytań według ustawień. Po ich zmianie niepotrzebne znikają razem z odpowiedziami.
CREATE FUNCTION catalog.plan_searches() RETURNS void
LANGUAGE sql SET search_path = '' SET jit = off
AS $$
    WITH wanted AS MATERIALIZED (
        SELECT q.search, m::date AS month FROM (SELECT * FROM catalog.premiere_settings LIMIT 1) s CROSS JOIN catalog.premiere_places p CROSS JOIN LATERAL (
            SELECT 'world' AS search WHERE s.movie_limit > 0
            UNION ALL SELECT k || ':' || c FROM unnest(p.places) c CROSS JOIN unnest('{cinema,digital}'::text[]) k WHERE s.movie_limit > 0
            UNION ALL SELECT DISTINCT k || ':' || n FROM catalog.platforms f CROSS JOIN unnest(f.networks) n CROSS JOIN unnest('{air,new}'::text[]) k WHERE f.enabled AND s.series_limit > 0
        ) q CROSS JOIN generate_series(date_trunc('month', current_date), date_trunc('month', current_date) + make_interval(months => s.months), interval '1 month') m
        WHERE s.enabled
    ), gone AS (DELETE FROM catalog.premiere_searches x WHERE NOT EXISTS (SELECT FROM wanted w WHERE w.search = x.search AND w.month = x.month))
    INSERT INTO catalog.premiere_searches (search, month) SELECT search, month FROM wanted ON CONFLICT DO NOTHING
$$;

-- Wynik sprawdzenia znalezionego tytułu. Odrzuconego, np. filmu, który był już w kinach, nie sprawdzamy drugi raz przez kilka tygodni.
CREATE TABLE catalog.probes (
    type       text NOT NULL,
    tmdb_id    integer NOT NULL,
    day        date,
    popularity double precision NOT NULL,
    -- NULL: jeszcze bez odpowiedzi.
    accepted   boolean,
    media_id   uuid,
    attempts   integer NOT NULL DEFAULT 0,
    -- Kiedy wolno sprawdzić ponownie.
    next_at    timestamptz NOT NULL,
    PRIMARY KEY (type, tmdb_id)
);
CREATE INDEX probes_media ON catalog.probes (media_id) WHERE media_id IS NOT NULL;

-- Czy ktokolwiek zrobił coś z tytułem. Kto i co, tego worker nie wie.
CREATE FUNCTION catalog.is_used(title uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT EXISTS (SELECT FROM availability.copies x WHERE x.media_id = title) OR EXISTS (SELECT FROM availability.decisions x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.watchlist x WHERE x.media_id = title) OR EXISTS (SELECT FROM user_data.ratings x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.watch_marks x WHERE x.media_id = title) OR EXISTS (SELECT FROM user_data.taste x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.vote_titles x WHERE x.media_id = title) OR EXISTS (SELECT FROM user_data.tracks x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.list_titles x WHERE x.media_id = title) OR EXISTS (SELECT FROM catalog.history x WHERE x.media_id = title)
$$;

-- Znalezione tytuły, które zajmują miejsce w limicie swojego miesiąca. Miesiąc wyznacza najbliższa premiera.
CREATE VIEW catalog.premiere_taken AS
SELECT m.media_id, m.type, date_trunc('month', d.day)::date AS month, d.day,
    coalesce((SELECT max(f.popularity) FROM catalog.found_titles f WHERE f.type = p.type AND f.tmdb_id = p.tmdb_id), p.popularity, 0) AS popularity
FROM catalog.media m CROSS JOIN LATERAL (
    SELECT min(c.day) AS day FROM catalog.premieres c WHERE c.media_id = m.media_id AND c.day >= date_trunc('month', current_date) AND (c.role = 'premiere' OR c.kind = 'air' AND c.episode = 1)
) d LEFT JOIN catalog.probes p ON p.media_id = m.media_id
WHERE m.added_by = 'premiere' AND d.day IS NOT NULL;

-- Czy w miesiącu jest miejsce. Gdy nie ma, weakest to najsłabszy tytuł przed premierą, którego nikt nie używa, o ile nowy jest wyraźnie popularniejszy (półtora raza).
CREATE FUNCTION catalog.premiere_room(kind text, opens date, wanted double precision) RETURNS TABLE (free boolean, weakest uuid)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
    WITH taken AS MATERIALIZED (SELECT t.* FROM catalog.premiere_taken t WHERE t.type = kind AND t.month = date_trunc('month', opens)::date),
    top AS (SELECT CASE kind WHEN 'movie' THEN s.movie_limit ELSE s.series_limit END AS most FROM catalog.premiere_settings s)
    SELECT (SELECT count(*) FROM taken) < top.most, CASE WHEN (SELECT count(*) FROM taken) >= top.most AND top.most > 0 THEN (
        SELECT t.media_id FROM taken t WHERE t.day > current_date AND t.popularity * 1.5 < wanted AND NOT catalog.is_used(t.media_id) ORDER BY t.popularity, t.media_id LIMIT 1) END
    FROM top
$$;

-- Następny znaleziony tytuł do sprawdzenia: najbliższy miesiąc, najpopularniejszy.
CREATE FUNCTION catalog.next_probe() RETURNS TABLE (type text, tmdb_id integer, day date, popularity double precision)
LANGUAGE sql STABLE SET search_path = '' SET jit = off
AS $$
    WITH found AS MATERIALIZED (
        SELECT f.type, f.tmdb_id, min(f.month) AS month, min(f.day) AS day, max(f.popularity) AS popularity FROM catalog.found_titles f GROUP BY 1, 2
    ), waiting AS MATERIALIZED (
        SELECT f.* FROM found f LEFT JOIN catalog.probes p ON p.type = f.type AND p.tmdb_id = f.tmdb_id
        -- Nowa data to powód, żeby sprawdzić od nowa.
        WHERE (p.tmdb_id IS NULL OR p.next_at <= now() OR p.attempts = 0 AND p.day IS DISTINCT FROM f.day) AND catalog.known_title(f.type, f.tmdb_id, NULL) IS NULL
    ), months AS MATERIALIZED (
        SELECT w.type, w.month, max(w.popularity) AS best FROM waiting w GROUP BY 1, 2
    ), open AS MATERIALIZED (
        SELECT m.type, m.month, r.free, t.popularity AS bar FROM months m CROSS JOIN LATERAL catalog.premiere_room(m.type, m.month, m.best) r LEFT JOIN catalog.premiere_taken t ON t.media_id = r.weakest
        WHERE r.free OR r.weakest IS NOT NULL
    )
    SELECT w.type, w.tmdb_id, w.day, w.popularity FROM waiting w JOIN open o USING (type, month)
    WHERE o.free OR w.popularity > o.bar * 1.5 ORDER BY w.month, w.popularity DESC, w.tmdb_id LIMIT 1
$$;

-- Dodaje sprawdzony tytuł, a gdy miesiąc jest pełny, usuwa najsłabszy. NULL: nie ma miejsca, ktoś go w międzyczasie dodał albo wyłączył wyszukiwanie.
CREATE FUNCTION catalog.accept_premiere(kind text, tmdb integer, imdb text, pl text, en text, title_year integer, opens date, wanted double precision) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    room record;
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    IF NOT (SELECT s.enabled AND v.enabled FROM catalog.premiere_settings s CROSS JOIN catalog.vod_settings v) OR catalog.known_title(kind, tmdb, imdb) IS NOT NULL THEN RETURN NULL; END IF;
    SELECT * INTO room FROM catalog.premiere_room(kind, opens, wanted);
    IF NOT room.free AND room.weakest IS NULL THEN RETURN NULL; END IF;
    IF room.weakest IS NOT NULL THEN PERFORM catalog.drop_title(room.weakest); END IF;
    -- Rok i dzień na świecie dopisze za chwilę zapis odpowiedzi z TMDB.
    RETURN catalog.add_title(kind, tmdb, imdb, pl, en, title_year, NULL, opens > current_date, 'premiere', NULL, now());
END
$$;

-- Najbliższa premiera filmu na świecie albo w wybranym kraju w tym okresie. NULL: nie ma żadnej.
CREATE FUNCTION catalog.opens_at(data jsonb, first date, last date) RETURNS date
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT min(x.day) FROM catalog.premiere_places s CROSS JOIN LATERAL catalog.place_releases(data, s.places) x WHERE x.role = 'premiere' AND x.day BETWEEN first AND last
$$;

-- Premiery nie są powodem, żeby dodać całą kolekcję: jeden nowy film ciągnąłby za sobą dziesiątki starych.
CREATE OR REPLACE VIEW catalog.collection_anchors AS
SELECT c.collection_id, m.media_id FROM catalog.vod_checks c JOIN catalog.media m USING (media_id)
WHERE c.collection_id IS NOT NULL AND (m.hidden_at IS NULL OR m.away) AND (m.added_by IS NULL OR m.added_by = 'request');

-- Jak często pytać TMDB. Śledzony tytuł, w którym coś jeszcze będzie, co dwa dni. Znaleziona premiera, której nikt nie używa: co dwa dni w ostatnim miesiącu
-- przed nią, wcześniej co tydzień, a potem co cztery tygodnie, tak jak części kolekcji. Reszta co tydzień.
CREATE OR REPLACE FUNCTION catalog.check_every(title uuid) RETURNS interval
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT CASE
        WHEN catalog.is_tracked(title) AND CASE m.type WHEN 'series' THEN m.series_status IS DISTINCT FROM 'ended'
            ELSE NOT EXISTS (SELECT FROM catalog.premieres p WHERE p.media_id = title AND (p.kind = 'digital' AND p.day < current_date - 7 OR p.day < current_date - 365)) END THEN interval '2 days'
        WHEN m.added_by = 'collection' THEN interval '28 days'
        WHEN m.added_by = 'premiere' AND NOT catalog.is_used(title) THEN coalesce((SELECT CASE WHEN min(p.day) <= current_date + 31 THEN interval '2 days' WHEN min(p.day) IS NOT NULL THEN interval '7 days' END
            FROM catalog.premieres p WHERE p.media_id = title AND p.day >= current_date), interval '28 days')
        ELSE interval '7 days' END
    FROM catalog.media m WHERE m.media_id = title
$$;

GRANT EXECUTE ON FUNCTION catalog.plan_searches(), catalog.place_releases(jsonb, text[]), catalog.place_premieres(uuid), catalog.places_changed(), catalog.is_used(uuid), catalog.next_probe(),
    catalog.premiere_room(text, date, double precision), catalog.accept_premiere(text, integer, text, text, text, integer, date, double precision), catalog.opens_at(jsonb, date, date) TO filmodex_catalog;

-- Daty, których portal jeszcze nie zna w nowej postaci, pobieramy raz, równo rozłożone na najbliższą dobę. Dwie minuty zapasu na wyłączenie poprzedniego workera.
UPDATE catalog.vod_checks SET next_check_at = least(next_check_at, now() + interval '2 minutes' + random() * interval '1 day') WHERE attempts = 0;

-- SUBSKRYPCJE

-- service to klucz z catalog.service_key, a nie numer, bo numery i nazwy odmian się zmieniają. name: jak serwis nazywał się przy wyborze.
CREATE TABLE user_data.subscriptions (
    user_id  uuid NOT NULL,
    service  text NOT NULL CHECK (length(service) BETWEEN 1 AND 100),
    name     text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
    added_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, service)
);
ALTER TABLE user_data.preferences
    ADD COLUMN subscription_visibility text NOT NULL DEFAULT 'me' CHECK (subscription_visibility IN ('me', 'friends', 'everyone')),
    -- Także serwisy bezpłatne i z reklamami.
    ADD COLUMN subscription_free boolean NOT NULL DEFAULT false,
    ADD COLUMN track_subscribed boolean NOT NULL DEFAULT false;
-- Pojawienie się w subskrypcji tej osoby.
ALTER TABLE user_data.tracks ADD COLUMN subscribed boolean NOT NULL DEFAULT false;

-- Jedyne miejsce z regułą, kto widzi czyje subskrypcje. Nie ma wyjątku dla administratora. Kto ich nie pokazuje i kto żadnych nie ma, wygląda tak samo.
CREATE FUNCTION user_data.visible_subscriptions(viewer uuid, people uuid[]) RETURNS TABLE (user_id uuid, service text, name text)
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT s.user_id, s.service, s.name FROM user_data.subscriptions s LEFT JOIN user_data.preferences p USING (user_id)
    WHERE s.user_id = ANY (people) AND (s.user_id = viewer OR CASE p.subscription_visibility
        WHEN 'everyone' THEN NOT user_data.apart(viewer, s.user_id)
        WHEN 'friends' THEN s.user_id IN (SELECT user_data.circle(viewer))
        ELSE false END)
$$;
GRANT EXECUTE ON FUNCTION user_data.visible_subscriptions(uuid, uuid[]) TO filmodex_user_data;

ALTER TABLE user_data.notices DROP CONSTRAINT notices_kind_check, ADD CONSTRAINT notices_kind_check CHECK (kind IN ('request_accepted', 'request_rejected', 'request_done', 'watchlist', 'linked',
    'new_request', 'moderation', 'server_silent', 'backup_failed', 'friend_invited', 'group_invited', 'vote_started', 'vote_ended', 'premiere', 'tracked_here', 'date_moved', 'in_subscription',
    'list_hidden', 'list_shown', 'list_reported'));

-- Funkcje bez zmian poza nowym powiadomieniem, subskrypcjami i tytułami z wyszukiwania premier.
CREATE OR REPLACE FUNCTION user_data.topic(kind text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE WHEN kind LIKE 'request\_%' THEN 'requests' WHEN kind = 'new_request' THEN 'new_requests' WHEN kind = 'server_silent' THEN 'servers'
    WHEN kind = 'backup_failed' THEN 'backups' WHEN kind IN ('friend_invited', 'group_invited', 'vote_started', 'vote_ended') THEN 'groups'
    WHEN kind IN ('premiere', 'tracked_here', 'date_moved', 'in_subscription') THEN 'tracking' ELSE kind END;

CREATE OR REPLACE FUNCTION user_data.notice_rows(person uuid) RETURNS TABLE (
    notice_id uuid, batch uuid, kind text, created_at timestamptz, read_at timestamptz, mail_id uuid, happened_at timestamptz, instance_id uuid, server text,
    request_id uuid, media_id uuid, title_pl text, title_en text, year integer, imdb_id text, tmdb_id integer, seasons integer[], reason text, amount integer,
    season integer, episode integer, episode_end integer, premiere text, day date, old_day date, list_id uuid, list_name text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
    WITH me AS (SELECT u.is_main_admin, u.is_moderator, ARRAY(SELECT a.instance_id FROM identity.instance_admins a WHERE a.user_id = person) AS managed FROM identity.users u WHERE u.user_id = person),
    mine AS MATERIALIZED (
        SELECT i.instance_id FROM availability.user_assignments a JOIN availability.instances i USING (instance_id)
        WHERE a.user_id = person AND i.is_active AND i.access_mode = 'assigned'
    ), pending AS MATERIALIZED (
        SELECT count(DISTINCT (c.instance_id, c.match_key))::integer AS amount FROM availability.copies c JOIN availability.instances i USING (instance_id)
        WHERE c.media_id IS NULL AND c.removed_at IS NULL AND c.type <> 'episode' AND c.pending_reason <> 'ignored' AND i.is_active
            AND (SELECT is_main_admin OR is_moderator FROM me)
    )
    SELECT n.notice_id, n.batch, n.kind, n.created_at, n.read_at, n.mail_id, n.happened_at, n.instance_id, i.name, n.request_id, coalesce(n.media_id, CASE WHEN n.kind = 'request_done' THEN t.media_id END),
        coalesce(t.title_pl, w.title_pl), coalesce(t.title_en, w.title_en), coalesce(t.year, w.year), t.imdb_id, t.tmdb_id, r.seasons, r.reason,
        CASE WHEN n.kind = 'moderation' THEN (SELECT p.amount FROM pending p) ELSE n.amount END,
        n.season, n.episode, n.episode_end, n.premiere, n.day, n.old_day, own.list_id, own.name
    -- Starszych niż 5000 ostatnich nie liczymy: dzwonek jest na każdej stronie.
    FROM (SELECT * FROM user_data.notices WHERE user_id = person ORDER BY created_at DESC LIMIT 5000) n CROSS JOIN me
    LEFT JOIN availability.instances i ON i.instance_id = n.instance_id
    LEFT JOIN user_data.lists own ON own.list_id = n.list_id AND own.user_id = person
    LEFT JOIN user_data.requests r ON r.request_id = n.request_id
    LEFT JOIN catalog.asked t ON t.asked_id = r.asked_id
    LEFT JOIN LATERAL (
        SELECT (SELECT title FROM catalog.media_titles x WHERE x.media_id = m.media_id ORDER BY language = 'pl' DESC, language = 'en' DESC, language LIMIT 1) AS title_pl,
            (SELECT title FROM catalog.media_titles x WHERE x.media_id = m.media_id ORDER BY language = 'en' DESC, language LIMIT 1) AS title_en, m.year
        FROM catalog.media m WHERE m.media_id = n.media_id AND m.hidden_at IS NULL
    ) w ON true
    WHERE CASE
        WHEN n.kind LIKE 'request\_%' THEN n.instance_id IN (SELECT instance_id FROM mine) AND EXISTS (SELECT FROM user_data.request_people p WHERE p.request_id = n.request_id AND p.user_id = person)
        WHEN n.kind IN ('premiere', 'date_moved', 'in_subscription') THEN w.title_en IS NOT NULL
        WHEN n.kind IN ('watchlist', 'tracked_here') THEN w.title_en IS NOT NULL AND EXISTS (SELECT FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
            WHERE c.media_id = n.media_id AND c.removed_at IS NULL AND c.type <> 'series' AND c.instance_id IN (SELECT instance_id FROM mine))
        WHEN n.kind = 'linked' THEN n.instance_id IN (SELECT instance_id FROM mine)
        WHEN n.kind IN ('new_request', 'server_silent') THEN me.is_main_admin OR n.instance_id = ANY (me.managed)
        WHEN n.kind = 'moderation' THEN (SELECT p.amount FROM pending p) > 0
        WHEN n.kind = 'backup_failed' THEN me.is_main_admin
        -- Zaproszenie znika, gdy ktoś na nie odpowie, cofnie je albo zablokuje drugą osobę.
        WHEN n.kind = 'friend_invited' THEN EXISTS (SELECT FROM user_data.friend_invitations f JOIN identity.users u ON u.user_id = f.from_id AND u.blocked_at IS NULL
            WHERE f.from_id = n.from_id AND f.to_id = person AND f.refused_at IS NULL AND NOT f.withdrawn AND f.created_at > now() - interval '30 days')
        WHEN n.kind = 'group_invited' THEN EXISTS (SELECT FROM user_data.group_invitations g
            WHERE g.group_id = n.group_id AND g.user_id = person AND g.refused_at IS NULL AND NOT g.withdrawn AND g.created_at > now() - interval '30 days')
        WHEN n.kind = 'vote_started' THEN EXISTS (SELECT FROM user_data.vote_people p WHERE p.vote_id = n.vote_id AND p.user_id = person)
        WHEN n.kind = 'vote_ended' THEN EXISTS (SELECT FROM user_data.group_members g WHERE g.group_id = n.group_id AND g.user_id = person)
        WHEN n.kind = 'list_hidden' THEN own.hidden IS NOT NULL
        WHEN n.kind = 'list_shown' THEN own.list_id IS NOT NULL AND own.hidden IS NULL
        WHEN n.kind = 'list_reported' THEN (me.is_main_admin OR me.is_moderator) AND EXISTS (SELECT FROM user_data.list_reports r JOIN user_data.lists l USING (list_id) WHERE r.list_id = n.list_id AND l.visibility = 'everyone')
        ELSE false END
$$;

DROP FUNCTION user_data.tracked(uuid);
CREATE OR REPLACE FUNCTION user_data.tracked(person uuid) RETURNS TABLE (user_id uuid, media_id uuid, season integer, kinds text[], server boolean, whole boolean, since timestamptz, collection_id integer, subscribed boolean)
LANGUAGE sql STABLE SECURITY DEFINER ROWS 500 SET search_path = ''
AS $$
    SELECT t.user_id, t.media_id, t.season, t.kinds, t.server, t.whole, t.created_at, NULL::integer, t.subscribed FROM user_data.tracks t
    WHERE t.media_id IS NOT NULL AND (person IS NULL OR t.user_id = person)
    UNION ALL
    SELECT t.user_id, c.media_id, 0, t.kinds, t.server, false, t.created_at, t.collection_id, t.subscribed
    FROM user_data.tracks t JOIN LATERAL (
        SELECT x.media_id FROM catalog.tmdb_titles x WHERE x.collection_id = t.collection_id
        UNION SELECT m.media_id FROM catalog.media m WHERE m.from_tmdb AND m.part_of = t.collection_id
    ) c ON true
    WHERE t.collection_id IS NOT NULL AND (person IS NULL OR t.user_id = person)
        AND NOT EXISTS (SELECT FROM user_data.tracks own WHERE own.user_id = t.user_id AND own.media_id = c.media_id)
$$;
REVOKE EXECUTE ON FUNCTION user_data.tracked(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.tracked(uuid) TO filmodex_user_data;

CREATE OR REPLACE FUNCTION user_data.collect_tracking(at timestamptz) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
DECLARE
    quiet date := (SELECT s.quiet_day FROM user_data.tracking_state s);
    -- Wiersze dostają wspólny numer na końcu.
    unset constant uuid := '00000000-0000-0000-0000-000000000000';
BEGIN
    -- 1. Premiery. O dniu premiery mówimy od 8 rano w strefie tej osoby. Zaległych sprzed więcej niż trzech dni nie nadrabiamy,
    -- a dzień, w którym ktoś zaczął śledzić, i wcześniejsze zna już ze strony tytułu.
    WITH tracked AS MATERIALIZED (SELECT * FROM user_data.tracked(NULL)),
    people AS MATERIALIZED (
        SELECT u.user_id, z.zone, ((at AT TIME ZONE z.zone) - interval '8 hours')::date AS today
        FROM identity.users u LEFT JOIN user_data.mail_preferences p USING (user_id) CROSS JOIN LATERAL (SELECT coalesce(p.time_zone, 'Europe/Warsaw') AS zone) z
        WHERE u.blocked_at IS NULL AND u.user_id IN (SELECT t.user_id FROM tracked t)
    ), dates AS MATERIALIZED (
        SELECT d.media_id, d.kind, d.season, d.episode, d.day, d.source FROM catalog.premiere_dates d JOIN catalog.media m ON m.media_id = d.media_id AND m.hidden_at IS NULL
        WHERE d.day BETWEEN (at - interval '5 days')::date AND (at + interval '1 day')::date AND d.media_id IN (SELECT t.media_id FROM tracked t)
    ), due AS (
        SELECT t.user_id, d.*, t.whole, CASE WHEN d.kind <> 'air' THEN d.kind WHEN t.whole THEN 'season:' || d.season ELSE 'air:' || d.season || 'x' || d.episode END AS event
        FROM tracked t JOIN people p ON p.user_id = t.user_id JOIN dates d ON d.media_id = t.media_id
        WHERE d.day > p.today - 3 AND d.day <= p.today AND d.day > (t.since AT TIME ZONE p.zone)::date AND (quiet IS NULL OR d.day > quiet)
            AND CASE WHEN d.kind = 'release' THEN t.kinds <> '{}' ELSE d.kind = ANY (t.kinds) END
            -- Wybór przy sezonie jest ważniejszy niż przy całym serialu.
            AND (t.season = 0 AND NOT EXISTS (SELECT FROM tracked o WHERE o.user_id = t.user_id AND o.media_id = t.media_id AND o.season = d.season AND o.season > 0) OR t.season = d.season AND t.season > 0)
            -- Cały sezon: dopiero ostatni odcinek, a wszystkie poprzednie muszą mieć daty.
            AND (d.kind <> 'air' OR NOT t.whole OR
                NOT EXISTS (SELECT FROM catalog.known_episodes k WHERE k.media_id = d.media_id AND k.season_number = d.season AND (k.air_date IS NULL OR k.air_date > d.day))
                AND coalesce((SELECT max((x->>'episodes')::integer) FROM catalog.vod v CROSS JOIN LATERAL jsonb_array_elements(v.season_list) x WHERE v.media_id = d.media_id AND (x->>'number')::integer = d.season),
                    CASE d.source WHEN 'tvdb' THEN 0 END) <= d.episode)
    ), told AS (
        INSERT INTO user_data.track_told AS o (user_id, media_id, event, day) SELECT DISTINCT ON (user_id, media_id, event) user_id, media_id, event, day FROM due ORDER BY user_id, media_id, event, day DESC
        -- Ten sam tytuł drugi raz tylko wtedy, gdy premiera okazała się dużo później.
        ON CONFLICT (user_id, media_id, event) DO UPDATE SET day = excluded.day, told_at = now() WHERE excluded.day > o.day + 7
        RETURNING user_id, media_id, event
    )
    INSERT INTO user_data.notices (batch, user_id, media_id, kind, season, episode, episode_end, amount, premiere, day)
    SELECT unset, d.user_id, d.media_id, 'premiere', nullif(d.season, 0), CASE WHEN NOT d.whole AND d.season > 0 THEN min(d.episode) END, CASE WHEN NOT d.whole AND d.season > 0 THEN max(d.episode) END,
        CASE WHEN NOT d.whole AND d.season > 0 THEN count(DISTINCT d.episode)::integer END, d.kind, max(d.day)
    FROM due d JOIN told USING (user_id, media_id, event) GROUP BY d.user_id, d.media_id, d.season, d.whole, d.kind;

    -- 2. Pojawienie się na serwerach tej osoby. Liczy się pierwszy plik: lepsza jakość i podmiana pliku to nie nowość.
    WITH tracked AS MATERIALIZED (SELECT * FROM user_data.tracked(NULL) t WHERE t.server),
    servers AS MATERIALIZED (
        SELECT i.instance_id, user_data.news_from(i.instance_id) AS news_from FROM availability.instances i
        WHERE i.is_active AND i.access_mode = 'assigned' AND NOT user_data.is_busy(i.instance_id)
    ), fresh AS MATERIALIZED (
        SELECT t.user_id, t.media_id, c.instance_id, c.copy_id, coalesce(c.season_number, 0) AS season, greatest(c.first_seen_at, a.created_at) AS since, p.part, c.type, c.episode_number
        FROM (SELECT DISTINCT user_id, media_id FROM tracked) t
        JOIN identity.users u ON u.user_id = t.user_id AND u.blocked_at IS NULL
        JOIN catalog.media m ON m.media_id = t.media_id AND m.hidden_at IS NULL
        JOIN availability.user_assignments a ON a.user_id = t.user_id
        JOIN servers s ON s.instance_id = a.instance_id AND s.news_from IS NOT NULL
        JOIN availability.copies c ON c.instance_id = a.instance_id AND c.media_id = t.media_id AND c.removed_at IS NULL AND c.type <> 'series'
        JOIN availability.libraries l ON l.instance_id = c.instance_id AND l.library_id = c.library_id
        CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) p(part)
        WHERE greatest(c.first_seen_at, a.created_at) > greatest(s.news_from, now() - interval '7 days')
    ), arrived AS (
        SELECT f.*, t.whole, CASE WHEN f.type = 'movie' THEN 'here' WHEN t.whole THEN 'here:season:' || f.season ELSE 'here:' || f.part END AS event
        FROM fresh f JOIN tracked t ON t.user_id = f.user_id AND t.media_id = f.media_id AND f.since > t.since
            AND (t.season = 0 AND NOT EXISTS (SELECT FROM tracked o WHERE o.user_id = t.user_id AND o.media_id = t.media_id AND o.season = f.season AND o.season > 0) OR t.season = f.season AND t.season > 0)
        WHERE NOT EXISTS (
            SELECT FROM availability.copies o JOIN availability.user_assignments a ON a.instance_id = o.instance_id AND a.user_id = f.user_id
            WHERE o.media_id = f.media_id AND o.type = f.type AND (o.instance_id, o.copy_id) <> (f.instance_id, f.copy_id) AND greatest(o.first_seen_at, a.created_at) < f.since
                AND (o.removed_at IS NULL OR o.removed_at > f.since - interval '7 days')
                AND f.part = ANY (availability.copy_parts(o.type, o.season_number, o.episode_number, o.episode_number_end, o.air_date, o.copy_id)))
    ), ready AS (
        SELECT a.* FROM arrived a WHERE a.type = 'movie' OR NOT a.whole
        UNION ALL
        SELECT a.* FROM arrived a JOIN (SELECT DISTINCT user_id, media_id, season FROM arrived WHERE whole AND type = 'episode') s USING (user_id, media_id, season)
        WHERE a.whole AND a.type = 'episode' AND user_data.season_complete(s.user_id, s.media_id, s.season)
    ), told AS (
        INSERT INTO user_data.track_told (user_id, media_id, event) SELECT DISTINCT user_id, media_id, event FROM ready ON CONFLICT DO NOTHING RETURNING user_id, media_id, event
    )
    INSERT INTO user_data.notices (batch, user_id, media_id, kind, season, episode, episode_end, amount)
    SELECT unset, r.user_id, r.media_id, 'tracked_here', CASE WHEN r.type = 'episode' THEN r.season END, CASE WHEN NOT r.whole THEN min(r.episode_number) END, CASE WHEN NOT r.whole THEN max(r.episode_number) END,
        CASE WHEN r.type = 'episode' AND NOT r.whole THEN count(DISTINCT r.part)::integer END
    FROM ready r JOIN told USING (user_id, media_id, event)
    -- To samo pojawienie się było już powiedziane przed chwilą, z prośby albo z listy „Chcę obejrzeć”.
    WHERE NOT EXISTS (
        SELECT FROM user_data.notices n LEFT JOIN user_data.requests q ON q.request_id = n.request_id LEFT JOIN catalog.asked k ON k.asked_id = q.asked_id
        WHERE n.user_id = r.user_id AND n.created_at = now() AND n.kind IN ('watchlist', 'request_done') AND coalesce(n.media_id, k.media_id) = r.media_id)
    GROUP BY r.user_id, r.media_id, r.type, r.season, r.whole;

    -- 3. Przesunięte daty. Tylko te, które kalendarz naprawdę teraz pokazuje, i jedna na tytuł: najbliższa.
    WITH moved AS (DELETE FROM catalog.premiere_moves RETURNING *),
    seen AS (
        SELECT DISTINCT t.user_id, m.* FROM moved m JOIN catalog.media x ON x.media_id = m.media_id AND x.hidden_at IS NULL
        JOIN catalog.premiere_dates d ON d.media_id = m.media_id AND d.kind = m.kind AND d.season = m.season AND d.episode = m.episode AND d.day = m.new_day
        JOIN user_data.tracked(NULL) t ON t.media_id = m.media_id AND t.since < m.moved_at AND t.season IN (0, m.season)
        JOIN identity.users u ON u.user_id = t.user_id AND u.blocked_at IS NULL
        WHERE m.old_day <> m.new_day AND CASE WHEN m.kind = 'release' THEN t.kinds <> '{}' ELSE m.kind = ANY (t.kinds) END
    )
    INSERT INTO user_data.notices (batch, user_id, media_id, kind, season, episode, amount, premiere, day, old_day)
    SELECT DISTINCT ON (s.user_id, s.media_id) unset, s.user_id, s.media_id, 'date_moved', nullif(s.season, 0), nullif(s.episode, 0), (count(*) OVER (PARTITION BY s.user_id, s.media_id))::integer, s.kind, s.new_day, s.old_day
    FROM seen s ORDER BY s.user_id, s.media_id, s.new_day, s.season, s.episode;

    -- 4. Pojawienie się w subskrypcji tej osoby. Oferta musi być nowsza niż śledzenie i niż sama subskrypcja, a o tytule mówimy raz.
    WITH mine AS MATERIALIZED (
        SELECT t.user_id, t.media_id, o.name, o.since, greatest(min(t.since), max(s.added_at)) AS known_from
        FROM user_data.tracked(NULL) t JOIN identity.users u ON u.user_id = t.user_id AND u.blocked_at IS NULL
        JOIN catalog.media m ON m.media_id = t.media_id AND m.hidden_at IS NULL
        JOIN catalog.vod v ON v.media_id = t.media_id AND v.status = 'available'
        JOIN catalog.vod_offers o ON o.media_id = t.media_id
        LEFT JOIN user_data.subscriptions s ON s.user_id = t.user_id AND s.service = o.service AND o.kind = 'flatrate'
        LEFT JOIN user_data.preferences p ON p.user_id = t.user_id
        WHERE t.subscribed AND (s.service IS NOT NULL OR o.kind IN ('free', 'ads') AND p.subscription_free)
        GROUP BY t.user_id, t.media_id, o.name, o.since
    ), fresh AS (
        SELECT DISTINCT ON (n.user_id, n.media_id) n.user_id, n.media_id, n.name FROM mine n
        WHERE n.since > greatest(n.known_from, now() - interval '7 days') AND (quiet IS NULL OR n.since::date > quiet)
            AND NOT EXISTS (SELECT FROM mine o WHERE o.user_id = n.user_id AND o.media_id = n.media_id AND o.since <= o.known_from)
        ORDER BY n.user_id, n.media_id, n.since, n.name
    ), told AS (
        INSERT INTO user_data.track_told (user_id, media_id, event) SELECT user_id, media_id, 'subscription' FROM fresh ON CONFLICT DO NOTHING RETURNING user_id, media_id
    )
    -- premiere: nazwa serwisu.
    INSERT INTO user_data.notices (batch, user_id, media_id, kind, premiere) SELECT unset, f.user_id, f.media_id, 'in_subscription', f.name FROM fresh f JOIN told USING (user_id, media_id);

    UPDATE user_data.notices n SET batch = b.batch FROM (
        SELECT p.user_id, p.kind, coalesce((SELECT o.batch FROM user_data.notices o WHERE o.user_id = p.user_id AND o.kind = p.kind AND o.read_at IS NULL AND o.batch <> unset
            AND o.created_at > now() - interval '1 day' ORDER BY o.created_at DESC LIMIT 1), gen_random_uuid()) AS batch
        FROM (SELECT DISTINCT o.user_id, o.kind FROM user_data.notices o WHERE o.batch = unset) p
    ) b WHERE n.batch = unset AND n.user_id = b.user_id AND n.kind = b.kind;
END
$$;

CREATE OR REPLACE FUNCTION catalog.add_requested(asked uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    t record;
    title uuid;
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    IF NOT (SELECT enabled FROM catalog.vod_settings) THEN RETURN; END IF;
    FOR t IN
        SELECT DISTINCT x.* FROM user_data.requests r JOIN catalog.asked_titles a ON a.asked_id = r.asked_id
        JOIN catalog.asked_titles x ON x.asked_id = coalesce(a.same_as, a.asked_id)
        WHERE r.state IN ('new', 'accepted') AND (asked IS NULL OR x.asked_id = (SELECT coalesce(o.same_as, o.asked_id) FROM catalog.asked_titles o WHERE o.asked_id = asked))
            AND x.found AND x.checked_at > now() - interval '180 days'
    LOOP
        title := catalog.add_title(t.type, t.tmdb_id, t.imdb_id, t.title_pl, t.title_en, t.year, NULL, false, 'request', NULL, t.checked_at);
        IF title IS NOT NULL AND t.poster IS NOT NULL AND t.poster_at > now() - interval '180 days' THEN
            -- Plakat z formularza prośby już jest, więc nie pobieramy go drugi raz.
            INSERT INTO catalog.covers (sha256, data) VALUES (encode(sha256(t.poster), 'hex'), t.poster) ON CONFLICT DO NOTHING;
            UPDATE catalog.media SET cover_sha256 = encode(sha256(t.poster), 'hex'), poster_path = t.poster_path, poster_at = t.poster_at WHERE media_id = title;
        ELSIF title IS NOT NULL AND t.poster_path IS NOT NULL THEN
            UPDATE catalog.media SET poster_path = t.poster_path, poster_next_at = now() WHERE media_id = title;
            UPDATE catalog.asked_titles SET poster_next_at = NULL WHERE asked_id = t.asked_id;
        END IF;
    END LOOP;
    -- Część kolekcji albo znaleziona premiera, o którą ktoś poprosił, nie czeka już za wszystkimi i sama nie zniknie. TMDB nie trzeba o nią pytać.
    WITH wanted AS (
        UPDATE catalog.media SET added_by = 'request' WHERE added_by IN ('collection', 'premiere') AND media_id = ANY (ARRAY(
            SELECT catalog.known_title(x.type, x.tmdb_id, x.imdb_id) FROM user_data.requests r JOIN catalog.asked_titles a ON a.asked_id = r.asked_id
            JOIN catalog.asked_titles x ON x.asked_id = coalesce(a.same_as, a.asked_id)
            WHERE r.state IN ('new', 'accepted') AND (asked IS NULL OR asked IN (a.asked_id, x.asked_id))))
        RETURNING media_id
    )
    UPDATE catalog.tmdb_queue SET priority = 2, scan_id = NULL WHERE priority > 2 AND media_id IN (SELECT media_id FROM wanted);
END
$$;

CREATE OR REPLACE FUNCTION catalog.absorb(spare uuid, kept uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    INSERT INTO user_data.watchlist SELECT (jsonb_populate_record(w, jsonb_build_object('media_id', kept))).* FROM user_data.watchlist w WHERE w.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.ratings SELECT (jsonb_populate_record(r, jsonb_build_object('media_id', kept))).* FROM user_data.ratings r WHERE r.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.watch_marks SELECT (jsonb_populate_record(w, jsonb_build_object('media_id', kept))).* FROM user_data.watch_marks w WHERE w.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.taste SELECT (jsonb_populate_record(t, jsonb_build_object('media_id', kept))).* FROM user_data.taste t WHERE t.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.tracks SELECT (jsonb_populate_record(t, jsonb_build_object('media_id', kept))).* FROM user_data.tracks t WHERE t.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.track_told SELECT (jsonb_populate_record(t, jsonb_build_object('media_id', kept))).* FROM user_data.track_told t WHERE t.media_id = spare ON CONFLICT DO NOTHING;
    -- Gdy oba tytuły są w jednym głosowaniu, zostaje ten właściwy ze swoimi głosami.
    UPDATE user_data.vote_titles t SET media_id = kept WHERE t.media_id = spare AND NOT EXISTS (SELECT FROM user_data.vote_titles k WHERE k.vote_id = t.vote_id AND k.media_id = kept);
    UPDATE user_data.votes SET winner = kept WHERE winner = spare;
    -- Gdy lista ma oba tytuły, zostaje ten właściwy ze swoim miejscem i notatką.
    UPDATE user_data.list_titles t SET media_id = kept WHERE t.media_id = spare AND NOT EXISTS (SELECT FROM user_data.list_titles k WHERE k.list_id = t.list_id AND k.media_id = kept);
    UPDATE user_data.notices SET media_id = kept WHERE media_id = spare;
    UPDATE catalog.history SET media_id = kept WHERE media_id = spare;
    UPDATE catalog.external_ids e SET media_id = kept WHERE e.media_id = spare
        AND NOT EXISTS (SELECT FROM catalog.external_ids k WHERE k.media_id = kept AND k.provider = e.provider)
        AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.media_id = kept AND e.provider = ANY (m.manual_fields));
    UPDATE catalog.media k SET added_by = 'request' FROM catalog.media s WHERE k.media_id = kept AND k.added_by <> 'request' AND s.media_id = spare AND s.added_by = 'request';
    PERFORM catalog.drop_title(spare);
END
$$;

CREATE OR REPLACE FUNCTION catalog.tidy_titles() RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    old uuid[];
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    UPDATE catalog.media SET is_announcement = false WHERE from_tmdb AND is_announcement AND released <= current_date AND NOT 'announcement' = ANY (manual_fields);
    old := ARRAY(SELECT media_id FROM catalog.media WHERE from_tmdb AND tmdb_at <= now() - interval '180 days');
    PERFORM catalog.empty_titles(old);
    UPDATE catalog.media SET hidden_at = now(), away = true WHERE media_id = ANY (old) AND hidden_at IS NULL;
    UPDATE catalog.media SET cover_sha256 = NULL, poster_at = NULL WHERE from_tmdb AND poster_at <= now() - interval '180 days' AND NOT 'cover' = ANY (manual_fields);
    IF NOT (SELECT enabled FROM catalog.vod_settings) THEN
        -- Gdyby mimo blokady coś zostało widoczne.
        UPDATE catalog.media SET hidden_at = now(), away = true WHERE from_tmdb AND hidden_at IS NULL;
        RETURN;
    END IF;

    -- Kolekcja, z której nie zostało nic.
    DELETE FROM user_data.tracks t WHERE t.collection_id IS NOT NULL AND NOT EXISTS (SELECT FROM catalog.vod_checks c WHERE c.collection_id = t.collection_id)
        AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.part_of = t.collection_id);
    PERFORM catalog.add_requested(NULL);
    PERFORM catalog.add_parts(NULL);
    PERFORM catalog.drop_title(m.media_id) FROM catalog.media m
    WHERE m.added_by = 'collection' AND (m.hidden_at IS NULL OR m.away)
        AND NOT EXISTS (SELECT FROM catalog.collection_anchors a WHERE a.collection_id = m.part_of)
        AND NOT catalog.is_used(m.media_id);
    -- Znaleziona premiera, której TMDB już nie zna albo która po zmianie danych premierą nie jest. Tytuł zostaje, gdy miał premierę, odkąd jest w katalogu.
    -- Po wyłączeniu wyszukiwania niczego nie usuwamy.
    IF (SELECT enabled FROM catalog.premiere_settings) THEN
        PERFORM catalog.drop_title(m.media_id) FROM catalog.media m JOIN catalog.vod_checks c USING (media_id)
        WHERE m.added_by = 'premiere' AND (m.hidden_at IS NULL OR m.away) AND c.checked_at IS NOT NULL
            AND (NOT c.found OR NOT EXISTS (SELECT FROM catalog.premieres p WHERE p.media_id = m.media_id AND (p.role = 'premiere' OR p.kind = 'air' AND p.episode = 1) AND p.day >= m.created_at::date - 1))
            AND NOT catalog.is_used(m.media_id);
    END IF;
END
$$;
