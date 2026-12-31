-- DANE O PLIKU

-- Z technical.file. NULL w każdej kolumnie znaczy „nie wiadomo”.
CREATE FUNCTION availability.track_codecs(tracks jsonb) RETURNS text[]
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN (SELECT coalesce(array_agg(DISTINCT lower(track->>'codec')), '{}') FROM jsonb_array_elements(tracks) track WHERE track->>'codec' <> '');
GRANT EXECUTE ON FUNCTION availability.track_codecs(jsonb) TO filmodex_availability, filmodex_search;

ALTER TABLE availability.copies
    -- Czy plugin w ogóle przysyła dane o pliku. Robi to od wersji 0.7.0.
    ADD COLUMN file_sent        boolean NOT NULL DEFAULT false,
    ADD COLUMN size_bytes       bigint,
    ADD COLUMN duration_seconds integer,
    ADD COLUMN bitrate          bigint,
    ADD COLUMN container        text,
    ADD COLUMN video_bitrate    bigint,
    ADD COLUMN frame_rate       double precision,
    ADD COLUMN bit_depth        integer,
    ADD COLUMN has_video        boolean,
    ADD COLUMN audio_count      integer GENERATED ALWAYS AS (jsonb_array_length(audio)) STORED,
    ADD COLUMN subtitle_count   integer GENERATED ALWAYS AS (jsonb_array_length(subtitles)) STORED,
    ADD COLUMN audio_codecs     text[] GENERATED ALWAYS AS (availability.track_codecs(audio)) STORED,
    ADD COLUMN subtitle_codecs  text[] GENERATED ALWAYS AS (availability.track_codecs(subtitles)) STORED,
    -- Po tym poznajemy, że ktoś podmienił plik.
    ADD COLUMN content_mark     text GENERATED ALWAYS AS (md5(coalesce(width::text, '') || '|' || coalesce(height::text, '') || '|' || coalesce(video_range, '') || '|' || coalesce(video_codec, '')
        || '|' || audio::text || '|' || subtitles::text)) STORED;
GRANT SELECT (file_sent, size_bytes, duration_seconds, bitrate, container, video_bitrate, frame_rate, bit_depth, has_video, audio_count, subtitle_count, audio_codecs, subtitle_codecs, content_mark, changed_at)
    ON availability.copies TO filmodex_search;

-- CZAS TRWANIA Z TMDB I TVDB, z tych samych odpowiedzi co reszta danych

ALTER TABLE catalog.vod_checks ADD COLUMN runtime_minutes integer;
ALTER TABLE catalog.episodes ADD COLUMN runtime_minutes integer;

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
    c.season_count, c.episode_count, c.found, c.error, c.season_list, c.runtime_minutes
FROM catalog.tmdb_lookups i
CROSS JOIN (SELECT enabled, country FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.vod_checks c ON c.media_id = i.media_id AND c.lookup = i.lookup AND c.country = s.country
    AND (c.checked_at IS NULL OR c.checked_at > now() - interval '180 days');

CREATE OR REPLACE VIEW catalog.known_episodes AS
SELECT e.media_id, e.season_number, e.episode_number, e.air_date, e.title_pl, e.title_en, e.search_titles, e.runtime_minutes
FROM catalog.episodes e JOIN catalog.tvdb t ON t.media_id = e.media_id
WHERE e.source = 'tvdb' AND t.enabled AND t.found AND t.checked_at IS NOT NULL;

-- POMIJANIE I PROGI

-- Pominięcia działów „quality” i „polish” zostają. Dotyczą teraz gotowych filtrów o jakości i o polskim dźwięku.
ALTER TABLE availability.tidy_skips
    DROP CONSTRAINT tidy_skips_area_check,
    ADD CONSTRAINT tidy_skips_area_check CHECK (area IN ('gaps', 'duplicates', 'quality', 'polish', 'doubt', 'other'));

-- Pominięcie jednego pliku. Obowiązuje, dopóki plik jest taki sam.
CREATE TABLE availability.file_skips (
    instance_id      uuid NOT NULL,
    copy_id          text NOT NULL,
    area             text NOT NULL CHECK (area IN ('quality', 'polish', 'doubt', 'other')),
    content_mark     text NOT NULL,
    size_bytes       bigint,
    duration_seconds integer,
    created_at       timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (instance_id, copy_id, area),
    FOREIGN KEY (instance_id, copy_id) REFERENCES availability.copies ON DELETE CASCADE
);
GRANT SELECT ON availability.file_skips TO filmodex_search;

-- Progi podejrzanych plików. Wartości domyślne powtarza DoubtLimits w kodzie, bo bez wiersza obowiązują te same.
ALTER TABLE availability.tidy_settings
    ALTER COLUMN low_below SET DEFAULT 720,
    ADD COLUMN short_percent integer NOT NULL DEFAULT 75 CHECK (short_percent BETWEEN 10 AND 95),
    ADD COLUMN long_percent  integer NOT NULL DEFAULT 150 CHECK (long_percent BETWEEN 110 AND 1000),
    ADD COLUMN low_percent   integer NOT NULL DEFAULT 12 CHECK (low_percent BETWEEN 1 AND 90),
    ADD COLUMN high_percent  integer NOT NULL DEFAULT 1000 CHECK (high_percent BETWEEN 150 AND 10000),
    ADD COLUMN short_movie   integer NOT NULL DEFAULT 20 CHECK (short_movie BETWEEN 1 AND 120);

-- WŁASNE FILTRY PLIKÓW

CREATE TABLE user_data.file_filters (
    filter_id  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id    uuid NOT NULL,
    name       text NOT NULL,
    -- Warunki, sortowanie i kolumny. Treść sprawdza portal przy zapisie i przy każdym użyciu.
    body       jsonb NOT NULL,
    position   integer NOT NULL DEFAULT 0,
    -- Widzą go administratorzy serwerów. Udostępnia tylko główny administrator.
    shared     boolean NOT NULL DEFAULT false,
    UNIQUE (user_id, name)
);
CREATE INDEX file_filters_shared ON user_data.file_filters (name) WHERE shared;

-- Gotowe filtry, których ktoś nie chce widzieć.
CREATE TABLE user_data.hidden_filters (
    user_id uuid NOT NULL,
    preset  text NOT NULL,
    PRIMARY KEY (user_id, preset)
);

-- Filtry udostępnione przez głównych administratorów. Kto stracił tę rolę, przestaje udostępniać.
CREATE FUNCTION user_data.shared_filters(viewer uuid) RETURNS TABLE (filter_id uuid, name text, body jsonb)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT f.filter_id, f.name, f.body FROM user_data.file_filters f JOIN identity.users u ON u.user_id = f.user_id
    WHERE f.shared AND f.user_id <> viewer AND u.is_main_admin AND u.blocked_at IS NULL ORDER BY f.name, f.filter_id
$$;
REVOKE EXECUTE ON FUNCTION user_data.shared_filters(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.shared_filters(uuid) TO filmodex_user_data;

-- GATUNKI SERIALI

-- TMDB łączy w serialach dwa gatunki w jeden, a Jellyfin powtarza to po swojemu. W katalogu są zawsze osobno.
-- Ta sama reguła dla nowych danych: CatalogRules.Genres.
UPDATE catalog.media_details d SET genres = n.genres
FROM (
    SELECT media_id, language, (
        SELECT jsonb_agg(name ORDER BY place) FROM (
            SELECT part AS name, min(g.position * 10 + p.position) AS place
            FROM jsonb_array_elements_text(s.genres) WITH ORDINALITY g(name, position),
                regexp_split_to_table(CASE WHEN lower(g.name) IN ('akcja i przygoda', 'sci-fi i fantasy', 'wojna i polityka') THEN replace(g.name, ' i ', ' & ') ELSE g.name END, '\s+&\s+') WITH ORDINALITY p(part, position)
            WHERE part <> '' GROUP BY part) parts) AS genres
    FROM catalog.media_details s
    WHERE jsonb_typeof(s.genres) = 'array' AND NOT 'genres' = ANY (s.manual_fields)
        AND s.genres::text ~* '( & |"akcja i przygoda"|"sci-fi i fantasy"|"wojna i polityka")'
) n
WHERE n.media_id = d.media_id AND n.language = d.language AND n.genres IS NOT NULL;

-- WYŁĄCZANIE TMDB W TRAKCIE PRACY

-- Czy TMDB jest włączone, wiadomo dopiero pod blokadą, którą bierze też przełącznik. Wcześniejszy odczyt mógł być już nieaktualny.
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
        ELSIF title IS NULL THEN
            -- Część kolekcji, o którą ktoś poprosił, nie czeka już za wszystkimi i nie zniknie razem z kolekcją.
            UPDATE catalog.media SET added_by = 'request' WHERE added_by = 'collection' AND media_id = catalog.known_title(t.type, t.tmdb_id, t.imdb_id) RETURNING media_id INTO title;
            UPDATE catalog.tmdb_queue SET priority = 2, scan_id = NULL WHERE media_id = title AND priority > 2;
        END IF;
    END LOOP;
END
$$;

CREATE OR REPLACE FUNCTION catalog.add_parts(collection integer) RETURNS bigint
LANGUAGE plpgsql
AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    IF NOT (SELECT enabled FROM catalog.vod_settings) THEN RETURN 0; END IF;
    RETURN (
        SELECT count(catalog.add_title('movie', p.tmdb_id, NULL, p.title_pl, p.title_en, NULL, p.released, p.released IS NULL OR p.released > current_date,
            'collection', p.collection_id, p.checked_at))
        FROM (
            SELECT p.*, c.checked_at FROM catalog.collection_parts p JOIN catalog.film_collections c USING (collection_id)
            WHERE (collection IS NULL OR p.collection_id = collection) AND c.checked_at > now() - interval '180 days'
                AND EXISTS (SELECT FROM catalog.collection_anchors a WHERE a.collection_id = p.collection_id)
                AND catalog.known_title('movie', p.tmdb_id, NULL) IS NULL
            ORDER BY p.collection_id, p.position OFFSET 0
        ) p);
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

    PERFORM catalog.add_requested(NULL);
    PERFORM catalog.add_parts(NULL);
    PERFORM catalog.drop_title(m.media_id) FROM catalog.media m
    WHERE m.added_by = 'collection' AND (m.hidden_at IS NULL OR m.away)
        AND NOT EXISTS (SELECT FROM catalog.collection_anchors a WHERE a.collection_id = m.part_of)
        AND NOT EXISTS (SELECT FROM availability.copies c WHERE c.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM availability.decisions d WHERE d.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM user_data.watchlist w WHERE w.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM user_data.ratings r WHERE r.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM user_data.watch_marks w WHERE w.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM catalog.history h WHERE h.media_id = m.media_id);
END
$$;
