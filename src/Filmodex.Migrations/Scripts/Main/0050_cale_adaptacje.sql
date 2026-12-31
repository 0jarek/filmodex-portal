-- TYTUŁY NA PODSTAWIE TEGO SAMEGO WCHODZĄ DO KATALOGU W CAŁOŚCI

-- work: dodany, bo powstał na podstawie tego samego dzieła co tytuł z katalogu.
ALTER TABLE catalog.media DROP CONSTRAINT media_added_by_check, ADD CONSTRAINT media_added_by_check CHECK (added_by IN ('request', 'collection', 'premiere', 'work'));

-- Numer z Wikidaty, którego TMDB nie zna. Dopóki się nie zmieni, tytułu nie dodajemy drugi raz.
ALTER TABLE catalog.work_items ADD COLUMN unknown_tmdb integer;

-- Dobór dzieł sprawdzony według zasad tej wersji portalu. Dopóki nie jest, dzieło niczego nie dodaje. Migracja, która zmienia te zasady, ustawia false.
ALTER TABLE catalog.works ADD COLUMN complete boolean NOT NULL DEFAULT false,
-- Same tytuły ze zwykłej kolekcji TMDB. Wylicza catalog.mark_repeats.
    ADD COLUMN repeats boolean NOT NULL DEFAULT false;

CREATE OR REPLACE FUNCTION catalog.save_work(saved integer, work jsonb, items jsonb, was_cut boolean) RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
    UPDATE catalog.works SET kind = work->>'kind', title_pl = work->>'titlePl', title_en = work->>'titleEn', author_pl = work->>'authorPl', author_en = work->>'authorEn', year = (work->>'year')::integer,
        cut = was_cut, complete = true, attempts = 0, checked_at = now(), next_check_at = now() + interval '55 days' + random() * interval '10 days'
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

CREATE OR REPLACE VIEW catalog.known_works AS
SELECT work_id, coalesce(own_kind, kind, 'book') AS kind, coalesce(own_title_pl, title_pl, own_title_en, title_en) AS title_pl, coalesce(own_title_en, title_en, own_title_pl, title_pl) AS title_en,
    coalesce(own_author, author_pl, author_en) AS author_pl, coalesce(own_author, author_en, author_pl) AS author_en, year, search_name, shown AND NOT repeats AS shown
FROM catalog.works
WHERE NOT hidden AND joined_to IS NULL AND NOT cut AND (wikidata IS NULL OR coalesce(own_kind, kind) IS NOT NULL) AND coalesce(own_title_pl, own_title_en, title_pl, title_en) IS NOT NULL;

-- vague: spoza katalogu, bez roku i bez numeru TMDB, więc nie ma czego pokazać ani liczyć. unknown: TMDB nie zna tego numeru.
CREATE OR REPLACE VIEW catalog.work_titles AS
SELECT DISTINCT ON (m.work_id, coalesce(f.media_id::text, i.item_id::text)) m.work_id, i.item_id, CASE WHEN f.here THEN f.media_id END AS media_id,
    i.type, i.title_pl, i.title_en, i.year, i.tmdb_id, i.imdb_id, m.original, f.here IS NOT TRUE AND i.year IS NULL AND i.tmdb_id IS NULL AS vague, i.tmdb_id IS NOT DISTINCT FROM i.unknown_tmdb AND i.tmdb_id IS NOT NULL AS unknown
FROM catalog.work_members m JOIN catalog.work_items i USING (item_id) JOIN catalog.work_media f USING (item_id)
WHERE NOT f.broken AND NOT f.gone
ORDER BY m.work_id, coalesce(f.media_id::text, i.item_id::text), m.original DESC, i.item_id;

-- To samo co work_titles, ale dopasowane jednym przejściem po numerach. Do list wszystkich dzieł, bo tam osobne szukanie każdej pozycji trwa za długo.
CREATE VIEW catalog.all_work_titles AS
WITH matched AS (
    SELECT item_id, media_id FROM catalog.work_items WHERE media_id IS NOT NULL
    UNION ALL SELECT i.item_id, e.media_id FROM catalog.work_items i JOIN catalog.external_ids e ON e.type = i.type AND e.value = i.tmdb_id::text WHERE i.media_id IS NULL AND e.provider = 'tmdb'
    UNION ALL SELECT i.item_id, e.media_id FROM catalog.work_items i JOIN catalog.external_ids e ON e.type = i.type AND e.value = i.imdb_id WHERE i.media_id IS NULL AND e.provider = 'imdb'
    UNION ALL SELECT i.item_id, t.media_id FROM catalog.work_items i JOIN catalog.tmdb_titles t ON t.tmdb_id = i.tmdb_id JOIN catalog.media o ON o.media_id = t.media_id AND o.type = i.type WHERE i.media_id IS NULL
), found AS (
    SELECT x.item_id, (array_agg(x.media_id))[1] AS media_id, count(DISTINCT x.media_id) > 1 AS broken, bool_or(m.hidden_at IS NOT NULL AND NOT m.away) AS gone, bool_or(m.hidden_at IS NULL) AS here
    FROM matched x JOIN catalog.media m USING (media_id) GROUP BY x.item_id
)
SELECT DISTINCT ON (m.work_id, coalesce(f.media_id::text, i.item_id::text)) m.work_id, i.item_id, CASE WHEN f.here THEN f.media_id END AS media_id, m.original,
    f.here IS NOT TRUE AND i.year IS NULL AND i.tmdb_id IS NULL AS vague
FROM catalog.work_members m JOIN catalog.work_items i USING (item_id) LEFT JOIN found f USING (item_id)
WHERE f.broken IS NOT TRUE AND f.gone IS NOT TRUE
ORDER BY m.work_id, coalesce(f.media_id::text, i.item_id::text), m.original DESC, i.item_id;
GRANT SELECT ON catalog.all_work_titles TO filmodex_search;

-- Dzieło, którego wszystkie tytuły są w jednej kolekcji z TMDB, tylko by ją powtarzało. Wystarczy jeden inny tytuł i zostaje. Dzieła, które poprawiał moderator, też zostają.
CREATE FUNCTION catalog.mark_repeats() RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(7311592045);
    WITH numbers AS MATERIALIZED (
        SELECT collection_id, tmdb_id FROM catalog.collection_parts UNION SELECT collection_id, tmdb_id FROM catalog.tmdb_titles WHERE collection_id IS NOT NULL
    ), sized AS MATERIALIZED (
        SELECT m.work_id, count(*) AS size FROM catalog.work_members m JOIN catalog.work_items i USING (item_id) WHERE num_nonnulls(i.year, i.tmdb_id, i.media_id, i.title_pl, i.title_en) > 0 GROUP BY 1
    ), alike AS MATERIALIZED (
        SELECT DISTINCT c.work_id FROM (
            SELECT m.work_id, n.collection_id, count(*) AS common FROM catalog.work_members m JOIN catalog.work_items i USING (item_id) JOIN numbers n ON n.tmdb_id = i.tmdb_id WHERE i.type = 'movie' GROUP BY 1, 2
        ) c JOIN sized s USING (work_id) WHERE c.common = s.size
    ), wanted AS (
        SELECT w.work_id, w.wikidata IS NOT NULL AND w.own_title_pl IS NULL AND w.own_title_en IS NULL AND w.own_author IS NULL AND w.own_kind IS NULL AND EXISTS (SELECT FROM alike a WHERE a.work_id = w.work_id)
            AND NOT EXISTS (SELECT FROM catalog.work_choices c WHERE c.work_id = w.work_id) AND NOT EXISTS (SELECT FROM catalog.works j WHERE j.joined_to = w.work_id) AS repeats
        FROM catalog.works w
    )
    UPDATE catalog.works w SET repeats = n.repeats FROM wanted n WHERE n.work_id = w.work_id AND w.repeats <> n.repeats;
END
$$;
GRANT EXECUTE ON FUNCTION catalog.mark_repeats() TO filmodex_catalog;

-- Dzieło otwiera tytuł, który jest w katalogu z własnego powodu, a nie dodany jako powiązany. Tak samo działają kolekcje (catalog.collection_anchors).
CREATE VIEW catalog.work_anchors AS
SELECT w.work_id, m.media_id FROM catalog.work_members w JOIN catalog.work_media f USING (item_id) JOIN catalog.media m ON m.media_id = f.media_id
WHERE NOT f.broken AND (m.hidden_at IS NULL OR m.away) AND (m.added_by IS NULL OR m.added_by IN ('request', 'premiere'));

-- Dzieła, których wszystkie tytuły mają być w katalogu.
CREATE VIEW catalog.open_works AS
SELECT k.work_id FROM catalog.known_works k WHERE k.shown AND (SELECT enabled FROM catalog.wikidata_settings) AND EXISTS (SELECT FROM catalog.work_anchors a WHERE a.work_id = k.work_id);

-- Dodaje brakujące tytuły otwartych dzieł. Dane, okładkę i ocenę pobiorą zwykłe kolejki.
CREATE FUNCTION catalog.add_related() RETURNS bigint
LANGUAGE plpgsql
AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    PERFORM catalog.mark_repeats();
    IF NOT (SELECT enabled FROM catalog.vod_settings) THEN RETURN 0; END IF;
    RETURN (
        SELECT count(catalog.add_title(i.type, i.tmdb_id, i.imdb_id, i.title_pl, i.title_en, i.year, NULL, coalesce(i.year > extract(year FROM now()), false), 'work', NULL, now()))
        FROM (
            SELECT DISTINCT i.* FROM catalog.open_works o JOIN catalog.works w USING (work_id) JOIN catalog.work_members m USING (work_id) JOIN catalog.work_items i USING (item_id)
            WHERE (w.wikidata IS NULL OR w.complete)
                -- TMDB zaraz powie, czy dzieło nie powtarza kolekcji. Dodamy je przy następnym sprawdzeniu.
                AND NOT EXISTS (SELECT FROM catalog.work_anchors a JOIN catalog.tmdb_queue q USING (media_id) WHERE a.work_id = o.work_id AND q.scan_id IS NULL AND q.attempts = 0)
                AND NOT EXISTS (SELECT FROM catalog.work_anchors a JOIN catalog.vod_checks c USING (media_id) JOIN catalog.film_collections f USING (collection_id) WHERE a.work_id = o.work_id AND f.checked_at IS NULL AND f.attempts = 0)
                AND i.tmdb_id IS NOT NULL AND i.tmdb_id IS DISTINCT FROM i.unknown_tmdb AND catalog.known_title(i.type, i.tmdb_id, i.imdb_id) IS NULL
            ORDER BY i.item_id OFFSET 0
        ) i);
END
$$;
GRANT EXECUTE ON FUNCTION catalog.add_related() TO filmodex_catalog;

-- Zmiana w kolekcji „na podstawie” nie znaczy, że ktoś używa tytułu: usunięty z niej tytuł ma wypaść z katalogu. Tytuł, który moderator sam do niej wskazał, zostaje.
CREATE OR REPLACE FUNCTION catalog.is_used(title uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT EXISTS (SELECT FROM availability.copies x WHERE x.media_id = title) OR EXISTS (SELECT FROM availability.decisions x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.watchlist x WHERE x.media_id = title) OR EXISTS (SELECT FROM user_data.ratings x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.watch_marks x WHERE x.media_id = title) OR EXISTS (SELECT FROM user_data.taste x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.vote_titles x WHERE x.media_id = title) OR EXISTS (SELECT FROM user_data.tracks x WHERE x.media_id = title)
        OR EXISTS (SELECT FROM user_data.list_titles x WHERE x.media_id = title) OR EXISTS (SELECT FROM catalog.history x WHERE x.media_id = title AND x.field IS DISTINCT FROM 'work')
        OR EXISTS (SELECT FROM catalog.work_items i JOIN catalog.work_choices c USING (item_id) WHERE i.media_id = title AND c.shown)
$$;

CREATE OR REPLACE FUNCTION catalog.drop_title(gone uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM FROM catalog.media WHERE media_id = gone AND from_tmdb FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'Tego wpisu nie wolno usunąć'; END IF;
    DELETE FROM user_data.watchlist WHERE media_id = gone;
    DELETE FROM user_data.ratings WHERE media_id = gone;
    DELETE FROM user_data.watch_marks WHERE media_id = gone;
    DELETE FROM user_data.taste WHERE media_id = gone;
    DELETE FROM user_data.tracks WHERE media_id = gone;
    DELETE FROM user_data.track_told WHERE media_id = gone;
    DELETE FROM user_data.vote_titles WHERE media_id = gone;
    DELETE FROM user_data.list_titles WHERE media_id = gone;
    UPDATE user_data.votes SET winner = NULL WHERE winner = gone;
    -- Zmiana w kolekcji „na podstawie” zostaje w historii, razem z nazwą tytułu, i dalej da się ją cofnąć.
    UPDATE catalog.history SET media_id = NULL WHERE media_id = gone AND field = 'work';
    DELETE FROM catalog.external_ids WHERE media_id = gone;
    DELETE FROM catalog.media_titles WHERE media_id = gone;
    DELETE FROM catalog.media_details WHERE media_id = gone;
    DELETE FROM catalog.media WHERE media_id = gone;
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
    -- Tytuł powiązany albo znaleziona premiera, o którą ktoś poprosił, nie czeka już za wszystkimi i sama nie zniknie. TMDB nie trzeba o nią pytać.
    WITH wanted AS (
        UPDATE catalog.media SET added_by = 'request' WHERE added_by IN ('collection', 'premiere', 'work') AND media_id = ANY (ARRAY(
            SELECT catalog.known_title(x.type, x.tmdb_id, x.imdb_id) FROM user_data.requests r JOIN catalog.asked_titles a ON a.asked_id = r.asked_id
            JOIN catalog.asked_titles x ON x.asked_id = coalesce(a.same_as, a.asked_id)
            WHERE r.state IN ('new', 'accepted') AND (asked IS NULL OR asked IN (a.asked_id, x.asked_id))))
        RETURNING media_id
    )
    UPDATE catalog.tmdb_queue SET priority = 2, scan_id = NULL WHERE priority > 2 AND media_id IN (SELECT media_id FROM wanted);
END
$$;

CREATE OR REPLACE FUNCTION catalog.tidy_titles() RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    old uuid[];
    opened integer[];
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
    -- Numer z Wikidaty bywa nieaktualny. Wpis, o którym TMDB nic nie wie, zostałby bez okładki i opisu.
    WITH unknown AS MATERIALIZED (
        SELECT m.media_id, m.type, e.value FROM catalog.media m JOIN catalog.vod_checks c USING (media_id) JOIN catalog.external_ids e ON e.media_id = m.media_id AND e.provider = 'tmdb'
        WHERE m.added_by = 'work' AND c.checked_at IS NOT NULL AND NOT c.found AND NOT catalog.is_used(m.media_id)
    ), noted AS (UPDATE catalog.work_items i SET unknown_tmdb = i.tmdb_id FROM unknown u WHERE i.type = u.type AND i.tmdb_id::text = u.value)
    SELECT array_agg(media_id) INTO old FROM unknown;
    PERFORM catalog.drop_title(u) FROM unnest(old) u;
    PERFORM catalog.add_related();
    -- Tytuł powiązany zostaje, dopóki trzyma go choć jedna kolekcja albo jedno dzieło, także inne niż to, dla którego powstał.
    opened := ARRAY(SELECT work_id FROM catalog.open_works);
    PERFORM catalog.drop_title(m.media_id) FROM catalog.media m
    WHERE m.added_by IN ('collection', 'work') AND (m.hidden_at IS NULL OR m.away) AND NOT catalog.is_used(m.media_id)
        AND NOT EXISTS (SELECT FROM catalog.collection_anchors a WHERE a.collection_id = m.part_of)
        AND NOT EXISTS (SELECT FROM catalog.external_ids e JOIN catalog.collection_parts p ON p.tmdb_id::text = e.value JOIN catalog.collection_anchors a USING (collection_id)
            WHERE e.media_id = m.media_id AND e.type = 'movie' AND e.provider = 'tmdb')
        AND NOT EXISTS (SELECT FROM catalog.works_of(m.media_id) w WHERE w = ANY (opened));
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

-- Dzieło, z którego nic już nie ma w katalogu poza tytułami dodanymi dla dzieł, znika, tak samo jak pozycja bez dzieła. Zmian moderatora nie ruszamy.
CREATE OR REPLACE FUNCTION catalog.tidy_works() RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
    DELETE FROM catalog.works w WHERE w.kind IS NOT NULL AND w.checked_at < now() - interval '1 day' AND NOT w.hidden AND w.joined_to IS NULL
        AND w.own_title_pl IS NULL AND w.own_title_en IS NULL AND w.own_author IS NULL AND w.own_kind IS NULL
        AND NOT EXISTS (SELECT FROM catalog.works j WHERE j.joined_to = w.work_id) AND NOT EXISTS (SELECT FROM catalog.work_choices c WHERE c.work_id = w.work_id)
        AND NOT EXISTS (SELECT FROM catalog.work_members t JOIN catalog.work_media f USING (item_id) JOIN catalog.media m ON m.media_id = f.media_id
            WHERE t.work_id = w.work_id AND NOT f.broken AND (m.hidden_at IS NULL OR m.away) AND m.added_by IS DISTINCT FROM 'work');
    DELETE FROM catalog.work_items i WHERE NOT EXISTS (SELECT FROM catalog.work_sources s WHERE s.item_id = i.item_id) AND NOT EXISTS (SELECT FROM catalog.work_choices c WHERE c.item_id = i.item_id)
        AND NOT EXISTS (SELECT FROM catalog.work_members m WHERE m.item_id = i.item_id);
END
$$;

-- Portal wyklucza teraz fikcyjne światy, gry, marki i franczyzy, więc rodzaj każdego dzieła trzeba sprawdzić jeszcze raz.
UPDATE catalog.works SET next_check_at = now(), attempts = 0 WHERE wikidata IS NOT NULL;
