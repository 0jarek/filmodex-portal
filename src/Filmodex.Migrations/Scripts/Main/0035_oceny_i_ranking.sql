-- Oceny z zewnątrz (plik IMDb i MDBList) i ranking.

ALTER TABLE catalog.tmdb_limiter DROP CONSTRAINT tmdb_limiter_name_check;
ALTER TABLE catalog.tmdb_limiter ADD CONSTRAINT tmdb_limiter_name_check CHECK (name IN ('api', 'images', 'tvdb', 'mdblist'));
INSERT INTO catalog.tmdb_limiter (name) VALUES ('mdblist');

-- Plik IMDb: najwyżej jedno pobranie na dobę. Samych danych pliku portal nie trzyma, tylko oceny tytułów z katalogu.
CREATE TABLE catalog.imdb_file (
    only_row   boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    enabled    boolean NOT NULL DEFAULT false,
    -- Wyłączenie i włączenie nie skraca przerwy.
    next_at    timestamptz NOT NULL DEFAULT now(),
    -- Znaczniki ostatniego przyjętego pliku. Usługa odpowiada dzięki nim „bez zmian”.
    etag       text,
    modified   timestamptz,
    tried_at   timestamptz,
    -- Ostatnia udana próba, także „bez zmian”.
    checked_at timestamptz,
    -- updated, unchanged, unavailable albo damaged.
    result     text,
    -- Ile ocen było w ostatnim dobrym pliku. Dużo krótszy uznajemy za ucięty.
    file_rows  integer,
    titles     integer NOT NULL DEFAULT 0
);
INSERT INTO catalog.imdb_file DEFAULT VALUES;

CREATE TABLE catalog.mdblist_settings (
    only_row        boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    -- Czy jest zapisany klucz. Uzgadnia to worker, bo klucz jest w osobnej bazie.
    enabled         boolean NOT NULL DEFAULT false,
    paused          boolean NOT NULL DEFAULT false,
    error           text,
    error_at        timestamptz,
    paused_until    timestamptz,
    failures        integer NOT NULL DEFAULT 0,
    last_failure_at timestamptz,
    -- Zapytania na dobę. Kolejka jest na starcie wyłączona, bo MDBList prosi o pytanie na żądanie, a nie według planu.
    queue_limit     integer NOT NULL DEFAULT 0 CHECK (queue_limit BETWEEN 0 AND 1000000),
    reserve_limit   integer NOT NULL DEFAULT 200 CHECK (reserve_limit BETWEEN 0 AND 1000000),
    -- Najkrótszy odstęp między sprawdzeniami tytułu. Najwyżej 6 dni, bo po 7 oceny znikają.
    min_hours       integer NOT NULL DEFAULT 24 CHECK (min_hours BETWEEN 1 AND 144),
    -- Liczby podane przez usługę. NULL, dopóki się nie odezwała.
    account_limit   integer,
    account_left    integer,
    resets_at       timestamptz,
    queue_used      integer NOT NULL DEFAULT 0,
    reserve_used    integer NOT NULL DEFAULT 0
);
INSERT INTO catalog.mdblist_settings DEFAULT VALUES;

CREATE TABLE catalog.mdblist_checks (
    media_id      uuid PRIMARY KEY REFERENCES catalog.media ON DELETE CASCADE,
    -- ID, o które pytaliśmy, np. 'tmdb:603'. Po zmianie ID wynik jest nieważny.
    lookup        text,
    -- Ktoś otworzył stronę tytułu albo tytuł właśnie doszedł.
    wanted_at     timestamptz,
    claimed_until timestamptz,
    attempts      integer NOT NULL DEFAULT 0,
    checked_at    timestamptz,
    -- Czy usługa miała jakąś ocenę.
    found         boolean NOT NULL DEFAULT false
);
CREATE INDEX mdblist_checks_wanted ON catalog.mdblist_checks (wanted_at) WHERE wanted_at IS NOT NULL;

CREATE TABLE catalog.outside_ratings (
    media_id   uuid NOT NULL REFERENCES catalog.media ON DELETE CASCADE,
    source     text NOT NULL CHECK (source IN ('imdb', 'metacritic', 'metacriticuser', 'trakt', 'tomatoes', 'popcorn', 'tmdb', 'letterboxd', 'rogerebert', 'myanimelist')),
    origin     text NOT NULL CHECK (origin IN ('imdb', 'mdblist')),
    -- ID, dla którego przyszła ocena.
    lookup     text NOT NULL,
    -- Sprowadzona do skali 0-10. Własną skalę źródła zna API.
    value      numeric(4, 2) NOT NULL CHECK (value BETWEEN 0 AND 10),
    votes      integer CHECK (votes >= 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (media_id, source, origin)
);
CREATE INDEX outside_ratings_source ON catalog.outside_ratings (source, media_id);

-- O co pytać MDBList. TMDB ma pierwszeństwo, bo ma je najwięcej tytułów.
CREATE VIEW catalog.mdblist_titles AS
SELECT m.media_id, m.created_at, m.type, e.provider, e.value, e.provider || ':' || e.value AS lookup
FROM catalog.media m CROSS JOIN LATERAL (
    SELECT provider, value FROM catalog.external_ids WHERE media_id = m.media_id AND provider IN ('tmdb', 'imdb') ORDER BY provider = 'tmdb' DESC LIMIT 1) e
WHERE m.hidden_at IS NULL;

-- Jedyne miejsce, które mówi, jakie oceny ma tytuł. Każde źródło jest tu raz: wygrywa to pobrane bezpośrednio, a MDBList uzupełnia resztę.
CREATE VIEW catalog.source_ratings AS
SELECT r.media_id, 'tmdb' AS source, r.value::numeric AS value, r.votes, 'tmdb' AS origin FROM catalog.ratings r WHERE r.source = 'tmdb'
UNION ALL
SELECT o.media_id, o.source, o.value, o.votes, o.origin FROM catalog.outside_ratings o
-- Podzapytania zamiast złączeń: przy złączeniu po ID baza spodziewa się jednego wiersza i wybiera plan wolniejszy kilkadziesiąt razy.
WHERE CASE o.origin
        WHEN 'imdb' THEN (SELECT enabled AND checked_at > now() - interval '180 days' FROM catalog.imdb_file)
        ELSE (SELECT enabled FROM catalog.mdblist_settings) AND o.updated_at > now() - interval '7 days' END
    AND (EXISTS (SELECT FROM catalog.external_ids e WHERE e.media_id = o.media_id AND e.provider || ':' || e.value = o.lookup)) IS TRUE
    AND (o.origin <> 'mdblist' OR o.source <> 'imdb' OR (SELECT enabled AND checked_at > now() - interval '180 days' FROM catalog.imdb_file) IS NOT TRUE OR NOT EXISTS (
        SELECT FROM catalog.outside_ratings f JOIN catalog.external_ids i ON i.media_id = f.media_id AND i.provider = 'imdb' AND f.lookup = 'imdb:' || i.value
        WHERE f.media_id = o.media_id AND f.source = 'imdb' AND f.origin = 'imdb'))
    AND (o.source <> 'tmdb' OR NOT EXISTS (SELECT FROM catalog.ratings r WHERE r.media_id = o.media_id AND r.source = 'tmdb'))
UNION ALL
SELECT media_id, 'community', value, votes, 'community' FROM catalog.community_ratings;
GRANT SELECT ON catalog.source_ratings TO filmodex_search;

-- To samo dla całego katalogu naraz, do rankingu i liczników. Baza źle zgaduje rozmiar wyniku tego widoku i łączy go potem kilka sekund,
-- a przy funkcji zna go z góry.
CREATE FUNCTION catalog.ratings_of(sources text[]) RETURNS TABLE (media_id uuid, source text, value numeric, votes integer, origin text)
LANGUAGE sql STABLE ROWS 40000 SET jit = off
AS $$ SELECT r.media_id, r.source, r.value, r.votes, r.origin FROM catalog.source_ratings r WHERE sources IS NULL OR r.source = ANY (sources) $$;
REVOKE EXECUTE ON FUNCTION catalog.ratings_of(text[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.ratings_of(text[]) TO filmodex_search;

-- Według czego układać ranking. NULL: jeszcze nie wybrano.
ALTER TABLE identity.users
    ADD COLUMN ranking_by text[],
    ADD COLUMN ranking_votes integer CHECK (ranking_votes >= 0);
