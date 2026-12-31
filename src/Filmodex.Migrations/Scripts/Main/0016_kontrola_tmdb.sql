-- Wspólny limit dla wszystkich workerów. "api" to zapytania do TMDB, "images" to pliki logotypów.
CREATE TABLE catalog.tmdb_limiter (
    name            text PRIMARY KEY CHECK (name IN ('api', 'images')),
    -- Najwcześniejszy start następnego zapytania.
    next_at         timestamptz NOT NULL DEFAULT now(),
    -- Terminy, do których najpóźniej skończą się zapytania w toku. Po awarii workera same tracą ważność.
    in_flight       timestamptz[] NOT NULL DEFAULT '{}',
    last_success_at timestamptz
);
INSERT INTO catalog.tmdb_limiter (name) VALUES ('api'), ('images');

ALTER TABLE catalog.vod_settings
    -- Wstrzymane przez administratora.
    ADD COLUMN paused          boolean NOT NULL DEFAULT false,
    -- Tyle nowych tytułów naraz idzie samo. Większa paczka czeka na wybór sposobu.
    ADD COLUMN batch_limit     integer NOT NULL DEFAULT 100 CHECK (batch_limit BETWEEN 0 AND 100000),
    ADD COLUMN error_at        timestamptz,
    -- Kolejne nieudane próby połączenia. Udane zapytanie zeruje licznik.
    ADD COLUMN failures        integer NOT NULL DEFAULT 0,
    ADD COLUMN last_failure_at timestamptz;

-- Duże paczki tytułów: pierwszy skan nowego serwera albo wiele nowych tytułów naraz.
CREATE TABLE catalog.tmdb_scans (
    scan_id     uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    -- Serwer, z którego są tytuły. NULL, gdy są z kilku.
    instance_id uuid,
    -- waiting: czeka na pierwszą pełną synchronizację; choice: czeka na wybór sposobu; idle: odłożony lub przerwany;
    -- stopped: zatrzymany po błędzie, czeka na decyzję administratora.
    state       text NOT NULL CHECK (state IN ('waiting', 'choice', 'running', 'paused', 'stopped', 'idle', 'done')),
    mode        text NOT NULL DEFAULT 'normal' CHECK (mode IN ('very_slow', 'slow', 'normal', 'later')),
    daily_limit integer CHECK (daily_limit > 0),
    hour_from   integer CHECK (hour_from BETWEEN 0 AND 23),
    hour_to     integer CHECK (hour_to BETWEEN 0 AND 23),
    time_zone   text NOT NULL DEFAULT 'UTC',
    -- Powód i chwila zatrzymania. Przed resume_at nie wolno wznowić.
    reason      text,
    stopped_at  timestamptz,
    resume_at   timestamptz,
    total       integer NOT NULL DEFAULT 0,
    next_at     timestamptz NOT NULL DEFAULT now(),
    day         date,
    day_count   integer NOT NULL DEFAULT 0,
    -- Starty ostatnich zapytań, do przybliżonego czasu. Zmiana tempa i przerwa zaczynają pomiar od nowa.
    recent      timestamptz[] NOT NULL DEFAULT '{}',
    created_at  timestamptz NOT NULL DEFAULT now(),
    finished_at timestamptz,
    CHECK ((hour_from IS NULL) = (hour_to IS NULL) AND hour_from IS DISTINCT FROM hour_to OR hour_from IS NULL)
);
CREATE UNIQUE INDEX tmdb_scans_instance ON catalog.tmdb_scans (instance_id) WHERE state = 'waiting';

-- Tytuły, o które trzeba zapytać. Odświeżania tu nie ma, bo ma termin w vod_checks.
CREATE TABLE catalog.tmdb_queue (
    media_id      uuid PRIMARY KEY REFERENCES catalog.media ON DELETE CASCADE,
    -- 1: ręczne, 2: bieżące, 3: skan.
    priority      integer NOT NULL CHECK (priority BETWEEN 1 AND 3),
    scan_id       uuid REFERENCES catalog.tmdb_scans,
    added_at      timestamptz NOT NULL DEFAULT now(),
    attempts      integer NOT NULL DEFAULT 0,
    claimed_until timestamptz,
    CHECK (priority <> 3 OR scan_id IS NOT NULL)
);
CREATE INDEX tmdb_queue_next ON catalog.tmdb_queue (priority, attempts, added_at, media_id);
CREATE INDEX tmdb_queue_scan ON catalog.tmdb_queue (scan_id);

ALTER TABLE catalog.vod_checks
    -- Dlaczego ostatnia próba się nie udała. NULL po udanej.
    ADD COLUMN error           text,
    ADD COLUMN vote_average    numeric(3, 1),
    ADD COLUMN vote_count      integer,
    -- Na razie tylko zapisane, żeby później nie pytać o wszystko drugi raz.
    ADD COLUMN trailer_key     text,
    ADD COLUMN collection_id   integer,
    ADD COLUMN collection_name text;

-- Jedyne miejsce, które wybiera pokazywaną ocenę. Zera głosów worker nie zapisuje.
CREATE VIEW catalog.ratings AS
SELECT m.media_id, coalesce(c.vote_average, m.community_rating) AS value,
    CASE WHEN c.vote_average IS NOT NULL THEN 'tmdb' WHEN m.community_rating IS NOT NULL THEN 'jellyfin' END AS source,
    CASE WHEN c.vote_average IS NOT NULL THEN c.vote_count END AS votes
FROM catalog.media m
CROSS JOIN (SELECT enabled FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.external_ids tmdb ON tmdb.media_id = m.media_id AND tmdb.provider = 'tmdb'
LEFT JOIN catalog.external_ids imdb ON imdb.media_id = m.media_id AND imdb.provider = 'imdb'
LEFT JOIN catalog.vod_checks c ON s.enabled AND c.media_id = m.media_id AND c.lookup = coalesce('tmdb:' || tmdb.value, 'imdb:' || imdb.value)
    AND c.checked_at > now() - interval '180 days';
GRANT SELECT ON catalog.ratings TO filmodex_search;

-- Dotychczasowe wyniki wygasłyby prawie jednocześnie. Rozkładamy je na cały tydzień, a przy okazji filmy dostaną ocenę.
UPDATE catalog.vod_checks SET next_check_at = now() + interval '2 minutes' + random() * interval '7 days';
