-- TYTUŁY, KTÓRYCH NIE MA NA ŻADNYM SERWERZE

-- Z próśb i z kolekcji. To zwykłe wpisy w katalogu, ale ich treść pochodzi z TMDB. Gdy plugin przyśle taki tytuł,
-- treść z TMDB znika i zastępują ją dane z Jellyfina (catalog.arrive).
ALTER TABLE catalog.media
    -- Tytuły, opis, rok, czas, gatunki i okładka są z TMDB. Taki wpis nie ma plików.
    ADD COLUMN from_tmdb      boolean NOT NULL DEFAULT false,
    ADD COLUMN added_by       text CHECK (added_by IN ('request', 'collection')),
    -- Kolekcja, dla której powstał wpis.
    ADD COLUMN part_of        integer,
    -- Z kiedy są te dane. Mają najwyżej 180 dni, tak jak wszystko z TMDB.
    ADD COLUMN tmdb_at        timestamptz,
    ADD COLUMN released       date,
    -- Ukryty nie przez moderatora, tylko dlatego, że TMDB jest wyłączone albo dane wygasły. Wraca sam.
    ADD COLUMN away           boolean NOT NULL DEFAULT false,
    ADD COLUMN poster_path    text CHECK (poster_path ~ '^/[A-Za-z0-9]{1,64}\.(jpg|png)$' AND poster_path !~ '\n'),
    ADD COLUMN poster_at      timestamptz,
    ADD COLUMN poster_next_at timestamptz,
    ADD COLUMN poster_tries   integer NOT NULL DEFAULT 0,
    ADD CONSTRAINT media_away CHECK (NOT away OR hidden_at IS NOT NULL AND from_tmdb),
    ADD CONSTRAINT media_added CHECK ((added_by IS NOT NULL) = from_tmdb);
CREATE INDEX media_poster_next ON catalog.media (poster_next_at) WHERE poster_next_at IS NOT NULL;
CREATE INDEX media_from_tmdb ON catalog.media (part_of) WHERE from_tmdb;
CREATE INDEX vod_checks_tmdb ON catalog.vod_checks (tmdb_id) WHERE tmdb_id IS NOT NULL;

ALTER TABLE catalog.media_titles
    DROP CONSTRAINT media_titles_source_check,
    ADD CONSTRAINT media_titles_source_check CHECK (source IN ('import', 'manual', 'tmdb'));

-- 4: części kolekcji. Czekają za wszystkimi innymi tytułami.
ALTER TABLE catalog.tmdb_queue
    DROP CONSTRAINT tmdb_queue_priority_check,
    ADD CONSTRAINT tmdb_queue_priority_check CHECK (priority BETWEEN 1 AND 4);

-- Szuka tytułu po numerach, także ukrytego. Zna też numer z TMDB, który portal sam ustalił dla filmu z ID z IMDb.
CREATE FUNCTION catalog.known_title(kind text, tmdb integer, imdb text) RETURNS uuid
LANGUAGE sql STABLE
RETURN coalesce(
    (SELECT e.media_id FROM catalog.external_ids e WHERE e.type = kind AND e.provider = 'tmdb' AND e.value = tmdb::text),
    (SELECT e.media_id FROM catalog.external_ids e WHERE e.type = kind AND e.provider = 'imdb' AND e.value = imdb),
    (SELECT c.media_id FROM catalog.vod_checks c JOIN catalog.media m USING (media_id) JOIN catalog.tmdb_lookups l ON l.media_id = c.media_id AND l.lookup = c.lookup
        WHERE c.tmdb_id = tmdb AND m.type = kind AND c.found ORDER BY m.from_tmdb, m.created_at LIMIT 1));

-- Dodaje tytuł. NULL, gdy już jest albo nie ma jak go nazwać.
CREATE FUNCTION catalog.add_title(kind text, tmdb integer, imdb text, pl text, en text, title_year integer, premiere date, announced boolean,
    origin text, collection integer, fetched timestamptz) RETURNS uuid
LANGUAGE plpgsql
AS $$
DECLARE
    title uuid;
BEGIN
    -- Ta sama blokada co przy imporcie (CatalogRules.Lock), więc dwie prośby naraz dadzą jeden wpis.
    PERFORM pg_advisory_xact_lock(7311592029);
    IF tmdb IS NULL OR coalesce(pl, en) IS NULL OR catalog.known_title(kind, tmdb, imdb) IS NOT NULL THEN RETURN NULL; END IF;
    title := uuidv7();
    INSERT INTO catalog.media (media_id, type, year, from_tmdb, added_by, part_of, tmdb_at, released, is_announcement)
    VALUES (title, kind, coalesce(extract(year FROM premiere)::integer, title_year), true, origin, collection, fetched, premiere, announced);
    INSERT INTO catalog.external_ids (type, provider, value, media_id)
    SELECT kind, provider, value, title FROM (VALUES ('tmdb', tmdb::text), ('imdb', imdb)) i(provider, value) WHERE value IS NOT NULL;
    INSERT INTO catalog.media_titles (media_id, language, title, source)
    SELECT title, language, name, 'tmdb' FROM (VALUES ('pl', pl), ('en', en)) n(language, name) WHERE name IS NOT NULL;
    RETURN title;
END
$$;

-- Tytuły z otwartych próśb, które TMDB już potwierdziło. NULL: wszystkie. Woła to portal po wysłaniu prośby i worker po sprawdzeniu linku.
-- Prośba wycofana przed sprawdzeniem niczego nie dodaje. Tytuł raz dodany zostaje.
CREATE FUNCTION catalog.add_requested(asked uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    t record;
    title uuid;
BEGIN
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
REVOKE EXECUTE ON FUNCTION catalog.add_requested(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.add_requested(uuid) TO filmodex_catalog;

-- Film, który nie jest tylko częścią dodaną dla kolekcji. Bez niego kolekcja nie ma powodu być w katalogu.
CREATE VIEW catalog.collection_anchors AS
SELECT c.collection_id, m.media_id FROM catalog.vod_checks c JOIN catalog.media m USING (media_id)
WHERE c.collection_id IS NOT NULL AND (m.hidden_at IS NULL OR m.away) AND m.added_by IS DISTINCT FROM 'collection';

-- Dodaje brakujące części. NULL: wszystkich kolekcji. Część sama nie jest powodem, więc nie ciągnie za sobą następnych.
CREATE FUNCTION catalog.add_parts(collection integer) RETURNS bigint
LANGUAGE sql
AS $$
    SELECT count(catalog.add_title('movie', p.tmdb_id, NULL, p.title_pl, p.title_en, NULL, p.released, p.released IS NULL OR p.released > current_date,
        'collection', p.collection_id, p.checked_at))
    FROM (
        SELECT p.*, c.checked_at FROM catalog.collection_parts p JOIN catalog.film_collections c USING (collection_id)
        WHERE (collection IS NULL OR p.collection_id = collection) AND c.checked_at > now() - interval '180 days' AND (SELECT enabled FROM catalog.vod_settings)
            AND EXISTS (SELECT FROM catalog.collection_anchors a WHERE a.collection_id = p.collection_id)
            AND catalog.known_title('movie', p.tmdb_id, NULL) IS NULL
        ORDER BY p.collection_id, p.position OFFSET 0
    ) p
$$;

-- Zapisuje treść z TMDB: titlePl, titleEn, overviewPl, overviewEn, original, genres, runtime, released, endYear, status, poster. Ręcznych poprawek nie rusza.
CREATE FUNCTION catalog.fill_title(filled uuid, data jsonb) RETURNS void
LANGUAGE sql
AS $$
    UPDATE catalog.media SET tmdb_at = now(), updated_at = now(), released = (data->>'released')::date,
        original_title = CASE WHEN 'originalTitle' = ANY (manual_fields) THEN original_title ELSE data->>'original' END,
        year = CASE WHEN 'year' = ANY (manual_fields) THEN year ELSE extract(year FROM (data->>'released')::date)::integer END,
        end_year = CASE WHEN 'endYear' = ANY (manual_fields) THEN end_year ELSE (data->>'endYear')::integer END,
        series_status = CASE WHEN 'seriesStatus' = ANY (manual_fields) THEN series_status ELSE data->>'status' END,
        runtime_minutes = CASE WHEN 'runtimeMinutes' = ANY (manual_fields) THEN runtime_minutes ELSE (data->>'runtime')::integer END,
        is_announcement = CASE WHEN 'announcement' = ANY (manual_fields) THEN is_announcement ELSE coalesce((data->>'released')::date > current_date, true) END,
        hidden_at = CASE WHEN NOT away THEN hidden_at END, away = false,
        cover_sha256 = CASE WHEN 'cover' = ANY (manual_fields) OR data->>'poster' IS NOT NULL THEN cover_sha256 END,
        poster_next_at = CASE WHEN data->>'poster' IS NULL OR 'cover' = ANY (manual_fields) OR poster_path = data->>'poster' AND poster_at > now() - interval '90 days' THEN NULL ELSE now() END,
        poster_path = data->>'poster', poster_tries = 0
    WHERE media_id = filled AND from_tmdb;
    DELETE FROM catalog.media_titles WHERE media_id = filled AND source = 'tmdb';
    INSERT INTO catalog.media_titles (media_id, language, title, source)
    SELECT filled, language, name, 'tmdb' FROM (VALUES ('pl', data->>'titlePl'), ('en', coalesce(data->>'titleEn', data->>'original'))) n(language, name) WHERE name IS NOT NULL
    ON CONFLICT DO NOTHING;
    DELETE FROM catalog.media_details WHERE media_id = filled AND manual_fields = '{}';
    -- Gatunki muszą być w każdym wierszu, bo strona czyta jeden.
    INSERT INTO catalog.media_details AS d (media_id, language, overview, genres)
    SELECT filled, language, overview, data->'genres' FROM (VALUES ('pl', data->>'overviewPl'), ('en', data->>'overviewEn')) n(language, overview) WHERE overview IS NOT NULL OR language = 'en'
    ON CONFLICT (media_id, language) DO UPDATE SET overview = CASE WHEN 'overview' = ANY (d.manual_fields) THEN d.overview ELSE excluded.overview END,
        genres = CASE WHEN 'genres' = ANY (d.manual_fields) THEN d.genres ELSE excluded.genres END;
$$;

-- Usuwa treść z TMDB, ale nie sam wpis ani ręczne poprawki.
CREATE FUNCTION catalog.empty_titles(titles uuid[]) RETURNS void
LANGUAGE sql
AS $$
    DELETE FROM catalog.media_titles WHERE media_id = ANY (titles) AND source = 'tmdb';
    DELETE FROM catalog.media_details WHERE media_id = ANY (titles) AND manual_fields = '{}';
    UPDATE catalog.media_details SET overview = CASE WHEN 'overview' = ANY (manual_fields) THEN overview END, genres = CASE WHEN 'genres' = ANY (manual_fields) THEN genres END
    WHERE media_id = ANY (titles);
    UPDATE catalog.media SET tmdb_at = NULL, released = NULL, original_title = CASE WHEN 'originalTitle' = ANY (manual_fields) THEN original_title END,
        year = CASE WHEN 'year' = ANY (manual_fields) THEN year END, end_year = CASE WHEN 'endYear' = ANY (manual_fields) THEN end_year END,
        series_status = CASE WHEN 'seriesStatus' = ANY (manual_fields) THEN series_status END, runtime_minutes = CASE WHEN 'runtimeMinutes' = ANY (manual_fields) THEN runtime_minutes END,
        cover_sha256 = CASE WHEN 'cover' = ANY (manual_fields) THEN cover_sha256 END, poster_path = NULL, poster_at = NULL, poster_next_at = NULL, poster_tries = 0
    WHERE media_id = ANY (titles);
$$;

-- Tytuły właśnie przyszły z serwera: dane z TMDB ustępują, a import zapisuje swoje.
-- decided: tytuły wskazane przez moderatora. Import nie da im nazwy, więc dotychczasowa zostaje.
CREATE FUNCTION catalog.arrive(titles uuid[], decided uuid[], instance uuid) RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
    here uuid[] := ARRAY(SELECT m.media_id FROM catalog.media m WHERE m.from_tmdb AND (m.media_id = ANY (titles)
        OR m.media_id = ANY (decided) AND EXISTS (SELECT FROM catalog.media_titles t WHERE t.media_id = m.media_id)));
BEGIN
    IF here = '{}' THEN RETURN; END IF;
    UPDATE catalog.media_titles SET source = 'import' WHERE media_id = ANY (here) AND media_id <> ALL (titles) AND source = 'tmdb';
    PERFORM catalog.empty_titles(here);
    UPDATE catalog.media_details SET source_instance_id = instance WHERE media_id = ANY (here);
    UPDATE catalog.media SET from_tmdb = false, added_by = NULL, part_of = NULL, source_instance_id = instance,
        is_announcement = is_announcement AND 'announcement' = ANY (manual_fields), hidden_at = CASE WHEN NOT away THEN hidden_at END, away = false
    WHERE media_id = ANY (here);
END
$$;

-- Usuwa wpis z danymi z TMDB. Tylko taki, bo innych tytułów portal nie kasuje.
CREATE FUNCTION catalog.drop_title(gone uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM FROM catalog.media WHERE media_id = gone AND from_tmdb FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'Tego wpisu nie wolno usunąć'; END IF;
    DELETE FROM user_data.watchlist WHERE media_id = gone;
    DELETE FROM user_data.ratings WHERE media_id = gone;
    DELETE FROM user_data.watch_marks WHERE media_id = gone;
    DELETE FROM catalog.external_ids WHERE media_id = gone;
    DELETE FROM catalog.media_titles WHERE media_id = gone;
    DELETE FROM catalog.media_details WHERE media_id = gone;
    DELETE FROM catalog.media WHERE media_id = gone;
END
$$;

-- Dwa wpisy okazały się jednym tytułem. Zbędny jest zawsze ten z danymi z TMDB. To, co dodały osoby, przechodzi do drugiego.
CREATE FUNCTION catalog.absorb(spare uuid, kept uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    INSERT INTO user_data.watchlist SELECT (jsonb_populate_record(w, jsonb_build_object('media_id', kept))).* FROM user_data.watchlist w WHERE w.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.ratings SELECT (jsonb_populate_record(r, jsonb_build_object('media_id', kept))).* FROM user_data.ratings r WHERE r.media_id = spare ON CONFLICT DO NOTHING;
    INSERT INTO user_data.watch_marks SELECT (jsonb_populate_record(w, jsonb_build_object('media_id', kept))).* FROM user_data.watch_marks w WHERE w.media_id = spare ON CONFLICT DO NOTHING;
    UPDATE user_data.notices SET media_id = kept WHERE media_id = spare;
    UPDATE catalog.history SET media_id = kept WHERE media_id = spare;
    UPDATE catalog.external_ids e SET media_id = kept WHERE e.media_id = spare
        AND NOT EXISTS (SELECT FROM catalog.external_ids k WHERE k.media_id = kept AND k.provider = e.provider)
        AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.media_id = kept AND e.provider = ANY (m.manual_fields));
    UPDATE catalog.media k SET added_by = 'request' FROM catalog.media s WHERE k.media_id = kept AND k.added_by = 'collection' AND s.media_id = spare AND s.added_by = 'request';
    PERFORM catalog.drop_title(spare);
END
$$;
REVOKE EXECUTE ON FUNCTION catalog.drop_title(uuid), catalog.absorb(uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.absorb(uuid, uuid) TO filmodex_catalog;

-- Który tytuł z katalogu dotyczy której otwartej prośby. NULL: wszystkie serwery. Kto może to zobaczyć, sprawdza portal.
CREATE FUNCTION user_data.title_requests(servers uuid[]) RETURNS TABLE (media_id uuid, request_id uuid, instance_id uuid)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT catalog.known_title(r.type, t.tmdb_id, coalesce(t.imdb_id, a.imdb_id)), r.request_id, r.instance_id
    FROM user_data.requests r JOIN catalog.asked_titles a ON a.asked_id = r.asked_id JOIN catalog.asked_titles t ON t.asked_id = coalesce(a.same_as, a.asked_id)
    WHERE r.state IN ('new', 'accepted') AND (servers IS NULL OR r.instance_id = ANY (servers))
$$;
REVOKE EXECUTE ON FUNCTION user_data.title_requests(uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.title_requests(uuid[]) TO filmodex_user_data;

-- Porządki co kilka minut: premiery, dane starsze niż 180 dni, brakujące wpisy i części kolekcji, której już nie ma.
CREATE FUNCTION catalog.tidy_titles() RETURNS void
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
    IF NOT (SELECT enabled FROM catalog.vod_settings) THEN RETURN; END IF;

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
REVOKE EXECUTE ON FUNCTION catalog.tidy_titles() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.tidy_titles() TO filmodex_catalog;

-- Przy wyłączonym TMDB portal nie pokazuje jego danych, więc takie tytuły znikają z katalogu. Oceny i listy osób zostają.
CREATE FUNCTION catalog.tmdb_switched() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    IF NEW.enabled THEN
        UPDATE catalog.media SET hidden_at = NULL, away = false WHERE away AND tmdb_at > now() - interval '180 days';
    ELSE
        UPDATE catalog.media SET hidden_at = now(), away = true WHERE from_tmdb AND hidden_at IS NULL;
    END IF;
    RETURN NULL;
END
$$;
CREATE TRIGGER tmdb_switched AFTER UPDATE OF enabled ON catalog.vod_settings
    FOR EACH ROW WHEN (OLD.enabled IS DISTINCT FROM NEW.enabled) EXECUTE FUNCTION catalog.tmdb_switched();

-- Część dodana przed chwilą nie ma jeszcze własnych danych, ale wiadomo, do której kolekcji należy.
CREATE OR REPLACE VIEW catalog.collection_titles AS
WITH titles AS MATERIALIZED (
    SELECT DISTINCT ON (t.collection_id, number.tmdb_id) t.collection_id, t.collection_name, m.media_id, m.year, number.tmdb_id
    FROM (SELECT media_id, tmdb_id, collection_id, collection_name FROM catalog.tmdb_titles
        UNION ALL SELECT media_id, NULL, part_of, NULL FROM catalog.media WHERE from_tmdb AND part_of IS NOT NULL) t
    JOIN catalog.media m ON m.media_id = t.media_id AND m.hidden_at IS NULL AND m.type = 'movie'
    LEFT JOIN catalog.external_ids e ON e.media_id = m.media_id AND e.provider = 'tmdb'
    CROSS JOIN LATERAL (SELECT coalesce(t.tmdb_id, CASE WHEN e.value ~ '^[0-9]{1,9}$' THEN e.value::integer END, -abs(hashtext(m.media_id::text))) AS tmdb_id) number
    WHERE t.collection_id IS NOT NULL
    ORDER BY t.collection_id, number.tmdb_id, t.collection_name NULLS LAST, m.media_id
), parts AS (
    SELECT p.* FROM catalog.collection_parts p JOIN catalog.film_collections c USING (collection_id)
    WHERE c.checked_at > now() - interval '180 days' AND p.collection_id IN (SELECT collection_id FROM titles)
)
SELECT coalesce(p.collection_id, t.collection_id) AS collection_id, coalesce(p.tmdb_id, t.tmdb_id) AS tmdb_id, t.media_id, p.position, p.title_pl, p.title_en,
    p.released, coalesce(extract(year FROM p.released)::integer, t.year) AS year,
    p.collection_id IS NOT NULL AND (p.released IS NULL OR p.released > current_date) AS announced,
    t.collection_name
FROM parts p FULL JOIN titles t ON t.collection_id = p.collection_id AND t.tmdb_id = p.tmdb_id;

-- Pozostałe funkcje działają z prawami tego, kto je woła.
GRANT EXECUTE ON FUNCTION catalog.known_title(text, integer, text), catalog.add_title(text, integer, text, text, text, integer, date, boolean, text, integer, timestamptz),
    catalog.add_parts(integer), catalog.fill_title(uuid, jsonb), catalog.empty_titles(uuid[]), catalog.arrive(uuid[], uuid[], uuid) TO filmodex_catalog;
