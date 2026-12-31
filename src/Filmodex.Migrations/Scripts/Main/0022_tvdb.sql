-- TVDB: lista sezonów i odcinków. Kolejka, skany i zatrzymania mają ten sam kształt co przy TMDB, więc obsługuje je ten sam kod.

ALTER TABLE catalog.tmdb_limiter DROP CONSTRAINT tmdb_limiter_name_check;
ALTER TABLE catalog.tmdb_limiter ADD CONSTRAINT tmdb_limiter_name_check CHECK (name IN ('api', 'images', 'tvdb'));
INSERT INTO catalog.tmdb_limiter (name) VALUES ('tvdb');

CREATE TABLE catalog.tvdb_settings (
    only_row        boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    -- Czy jest zapisany klucz. Uzgadnia to worker, bo klucz jest w osobnej bazie.
    enabled         boolean NOT NULL DEFAULT false,
    paused          boolean NOT NULL DEFAULT false,
    batch_limit     integer NOT NULL DEFAULT 100 CHECK (batch_limit BETWEEN 0 AND 100000),
    error           text,
    error_at        timestamptz,
    paused_until    timestamptz,
    failures        integer NOT NULL DEFAULT 0,
    last_failure_at timestamptz
);
INSERT INTO catalog.tvdb_settings DEFAULT VALUES;

CREATE TABLE catalog.tvdb_scans (LIKE catalog.tmdb_scans INCLUDING ALL);
CREATE TABLE catalog.tvdb_queue (LIKE catalog.tmdb_queue INCLUDING ALL,
    FOREIGN KEY (media_id) REFERENCES catalog.media ON DELETE CASCADE, FOREIGN KEY (scan_id) REFERENCES catalog.tvdb_scans);

CREATE TABLE catalog.tvdb_checks (
    media_id      uuid PRIMARY KEY REFERENCES catalog.media ON DELETE CASCADE,
    -- ID serialu w TVDB, o które pytaliśmy. Po zmianie ID wynik jest nieważny.
    lookup        text NOT NULL,
    attempts      integer NOT NULL DEFAULT 0,
    -- infinity: serial się zakończył, więc sam już nie wróci.
    next_check_at timestamptz NOT NULL,
    checked_at    timestamptz,
    -- Kiedy przyszła cała lista. Późniejsze sprawdzenia mogły tylko potwierdzić, że nic się nie zmieniło.
    full_at       timestamptz,
    found         boolean NOT NULL DEFAULT false,
    status        text,
    error         text
);
CREATE INDEX tvdb_checks_next ON catalog.tvdb_checks (next_check_at);

-- Odcinki, które istnieją, niezależnie od tego, czy ktoś ma ich pliki. Źródło jest w kluczu, bo później może dojść następne.
CREATE TABLE catalog.episodes (
    media_id       uuid NOT NULL REFERENCES catalog.media ON DELETE CASCADE,
    source         text NOT NULL CHECK (source IN ('tvdb')),
    season_number  integer NOT NULL CHECK (season_number >= 0),
    episode_number integer NOT NULL CHECK (episode_number >= 0),
    air_date       date,
    title_pl       text,
    title_en       text,
    PRIMARY KEY (media_id, source, season_number, episode_number)
);

-- ID TVDB z odpowiedzi TMDB. Przychodzi w tym samym zapytaniu co reszta.
ALTER TABLE catalog.vod_checks ADD COLUMN tvdb_id text;

CREATE OR REPLACE VIEW catalog.vod AS
SELECT i.media_id, s.enabled, s.country, i.lookup, c.next_check_at,
    c.checked_at, c.link,
    CASE
        WHEN NOT s.enabled THEN 'disabled'
        WHEN i.lookup IS NULL THEN 'unmatched'
        WHEN c.checked_at IS NULL THEN 'unchecked'
        WHEN NOT c.found THEN 'unmatched'
        WHEN EXISTS (SELECT FROM catalog.vod_offers o WHERE o.media_id = i.media_id) THEN 'available'
        ELSE 'none'
    END AS status,
    c.season_count, c.episode_count, c.found, c.error
FROM catalog.tmdb_lookups i
CROSS JOIN (SELECT enabled, country FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.vod_checks c ON c.media_id = i.media_id AND c.lookup = i.lookup AND c.country = s.country
    AND (c.checked_at IS NULL OR c.checked_at > now() - interval '180 days');

-- Jedyne miejsce, które mówi, o jaki serial pytać TVDB i czy wynik jest jeszcze ważny. ID z serwera lub od moderatora ma pierwszeństwo.
CREATE VIEW catalog.tvdb AS
SELECT i.media_id, s.enabled, i.lookup, c.next_check_at, c.checked_at, c.found, c.error, c.status
FROM (
    SELECT m.media_id, coalesce(
        (SELECT value FROM catalog.external_ids e WHERE e.media_id = m.media_id AND e.provider = 'tvdb'),
        (SELECT v.tvdb_id FROM catalog.vod_checks v JOIN catalog.tmdb_lookups l USING (media_id, lookup)
            WHERE v.media_id = m.media_id AND v.checked_at > now() - interval '180 days')) AS lookup
    FROM catalog.media m WHERE m.type = 'series') i
CROSS JOIN (SELECT enabled FROM catalog.tvdb_settings LIMIT 1) s
LEFT JOIN catalog.tvdb_checks c ON c.media_id = i.media_id AND c.lookup = i.lookup;

-- Odcinki, które wolno pokazać i porównywać z plikami. Na tym widoku może się oprzeć także zbiorczy ekran braków.
CREATE VIEW catalog.known_episodes AS
SELECT e.media_id, e.season_number, e.episode_number, e.air_date, e.title_pl, e.title_en
FROM catalog.episodes e JOIN catalog.tvdb t ON t.media_id = e.media_id
WHERE e.source = 'tvdb' AND t.enabled AND t.found AND t.checked_at IS NOT NULL;
GRANT SELECT ON catalog.known_episodes TO filmodex_search;
