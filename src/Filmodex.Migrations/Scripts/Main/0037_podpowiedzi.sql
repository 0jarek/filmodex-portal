-- Podpowiedzi „co obejrzeć”. Baza trzyma tylko to, co osoba sama kliknęła. Wyników i profilu gustu nie zapisujemy nigdzie.

-- no: „nie interesuje mnie”, like: „lubię” z wyboru na start. To nie jest ani obejrzenie, ani ocena.
CREATE TABLE user_data.taste (
    user_id  uuid NOT NULL,
    media_id uuid NOT NULL,
    kind     text NOT NULL CHECK (kind IN ('no', 'like')),
    at       timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, media_id)
);
CREATE INDEX taste_media ON user_data.taste (media_id);

ALTER TABLE user_data.preferences ADD COLUMN suggestions boolean NOT NULL DEFAULT true;

-- O co prosiła ta osoba, także gdy prośba jest już spełniona.
CREATE FUNCTION user_data.asked_by(viewer uuid) RETURNS TABLE (media_id uuid, asked_at timestamptz, is_open boolean)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT x.media_id, max(x.added_at), bool_or(x.is_open) FROM (
        SELECT catalog.known_title(r.type, t.tmdb_id, coalesce(t.imdb_id, a.imdb_id)) AS media_id, p.added_at, r.state IN ('new', 'accepted') AS is_open
        FROM user_data.request_people p JOIN user_data.requests r USING (request_id)
        JOIN catalog.asked_titles a ON a.asked_id = r.asked_id JOIN catalog.asked_titles t ON t.asked_id = coalesce(a.same_as, a.asked_id)
        WHERE p.user_id = viewer AND r.state <> 'rejected'
    ) x WHERE x.media_id IS NOT NULL GROUP BY x.media_id
$$;

-- Seriale, w których ostatni zaczęty sezon jest obejrzany w całości, a na serwerach tej osoby jest już następny.
CREATE FUNCTION user_data.new_seasons(viewer uuid) RETURNS TABLE (media_id uuid, season integer, seen_season integer)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
    WITH mine AS MATERIALIZED (
        SELECT w.media_id, w.part FROM user_data.watched w WHERE w.user_id = viewer AND w.part <> ''
    ), last AS MATERIALIZED (
        SELECT m.media_id, max(split_part(m.part, 'x', 1)::integer) AS season FROM mine m WHERE m.part ~ '^[1-9][0-9]{0,3}x[0-9]+$' GROUP BY m.media_id
    ), next AS MATERIALIZED (
        SELECT l.media_id, l.season AS seen_season, min(c.season_number) AS season
        FROM last l JOIN availability.visible_copies(viewer) v ON v.media_id = l.media_id
        JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
        WHERE c.type = 'episode' AND c.season_number > l.season GROUP BY l.media_id, l.season
    ), due AS (
        SELECT d.media_id, d.episode, bool_or(m.part IS NOT NULL) AS seen
        FROM user_data.episodes_due(ARRAY[viewer], ARRAY(SELECT n.media_id FROM next n)) d
        CROSS JOIN LATERAL unnest(d.parts) p(part) LEFT JOIN mine m ON m.media_id = d.media_id AND m.part = p.part
        WHERE d.basis <> 'elsewhere' GROUP BY d.media_id, d.episode
    )
    SELECT n.media_id, n.season, n.seen_season FROM next n JOIN due d ON d.media_id = n.media_id AND split_part(d.episode, 'x', 1) = n.seen_season::text
    WHERE NOT EXISTS (SELECT FROM user_data.in_progress p WHERE p.user_id = viewer AND p.media_id = n.media_id)
    GROUP BY n.media_id, n.season, n.seen_season HAVING bool_and(d.seen)
$$;
REVOKE EXECUTE ON FUNCTION user_data.asked_by(uuid), user_data.new_seasons(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.asked_by(uuid), user_data.new_seasons(uuid) TO filmodex_user_data;

-- Język oryginału z tej samej odpowiedzi TMDB co reszta danych.
ALTER TABLE catalog.vod_checks ADD COLUMN original_language text CHECK (original_language ~ '^[a-z]{2,3}$');
CREATE VIEW catalog.original_languages AS
SELECT media_id, c.original_language AS language FROM catalog.vod_checks c JOIN catalog.tmdb_titles USING (media_id) WHERE c.original_language IS NOT NULL;
GRANT SELECT ON catalog.original_languages TO filmodex_search;

-- Trzy funkcje bez zmian poza nową tabelą: usunięcie, połączenie i porządki tytułów spoza serwerów.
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
    DELETE FROM catalog.external_ids WHERE media_id = gone;
    DELETE FROM catalog.media_titles WHERE media_id = gone;
    DELETE FROM catalog.media_details WHERE media_id = gone;
    DELETE FROM catalog.media WHERE media_id = gone;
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
    UPDATE user_data.notices SET media_id = kept WHERE media_id = spare;
    UPDATE catalog.history SET media_id = kept WHERE media_id = spare;
    UPDATE catalog.external_ids e SET media_id = kept WHERE e.media_id = spare
        AND NOT EXISTS (SELECT FROM catalog.external_ids k WHERE k.media_id = kept AND k.provider = e.provider)
        AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.media_id = kept AND e.provider = ANY (m.manual_fields));
    UPDATE catalog.media k SET added_by = 'request' FROM catalog.media s WHERE k.media_id = kept AND k.added_by = 'collection' AND s.media_id = spare AND s.added_by = 'request';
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
        AND NOT EXISTS (SELECT FROM user_data.taste t WHERE t.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM catalog.history h WHERE h.media_id = m.media_id);
END
$$;
