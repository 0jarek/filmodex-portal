-- WŁASNE LISTY I STATYSTYKI

CREATE TABLE user_data.lists (
    list_id     uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id     uuid NOT NULL,
    name        text NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    description text CHECK (length(description) BETWEEN 1 AND 1000),
    visibility  text NOT NULL DEFAULT 'me' CHECK (visibility IN ('me', 'friends', 'everyone')),
    created_at  timestamptz NOT NULL DEFAULT now(),
    changed_at  timestamptz NOT NULL DEFAULT now(),
    -- Od kiedy widzą ją inni.
    shared_at   timestamptz,
    -- Decyzja moderatora: list ukrywa całą listę, a text samą nazwę, opis i notatki. Zostaje także wtedy, gdy autor zmieni widoczność.
    hidden      text CHECK (hidden IN ('list', 'text')),
    hidden_at   timestamptz,
    hidden_why  text CHECK (length(hidden_why) BETWEEN 1 AND 300),
    CHECK ((hidden IS NULL) = (hidden_at IS NULL) AND (hidden IS NULL) = (hidden_why IS NULL)),
    CHECK ((visibility = 'me') = (shared_at IS NULL))
);
CREATE INDEX lists_user ON user_data.lists (user_id);
CREATE INDEX lists_shared ON user_data.lists (shared_at DESC) WHERE visibility <> 'me';

CREATE TABLE user_data.list_titles (
    list_id  uuid NOT NULL REFERENCES user_data.lists ON DELETE CASCADE,
    media_id uuid NOT NULL,
    -- Kolejność, a nie numer do pokazania: mogą w niej być przerwy.
    place    integer NOT NULL,
    note     text CHECK (length(note) BETWEEN 1 AND 300),
    added_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (list_id, media_id)
);
CREATE INDEX list_titles_media ON user_data.list_titles (media_id);

-- Cudze listy we własnym menu. Autor zna tylko ich liczbę.
CREATE TABLE user_data.list_saves (
    list_id  uuid NOT NULL REFERENCES user_data.lists ON DELETE CASCADE,
    user_id  uuid NOT NULL,
    saved_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (list_id, user_id)
);
CREATE INDEX list_saves_user ON user_data.list_saves (user_id);

-- Kto zgłosił, wie tylko baza: chroni przed powtórnym zgłoszeniem. Znika po decyzji.
CREATE TABLE user_data.list_reports (
    list_id     uuid NOT NULL REFERENCES user_data.lists ON DELETE CASCADE,
    user_id     uuid NOT NULL,
    reason      text NOT NULL CHECK (reason IN ('offensive', 'personal', 'spam', 'other')),
    reported_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (list_id, user_id)
);

-- Jedyne miejsce z regułą, kto widzi czyją listę. Nie ma wyjątku dla administratora. Lista prywatna, ukryta, cudza po blokadzie i nieistniejąca
-- wyglądają tak samo: nie ma ich w wyniku. wanted: tylko ta lista. NULL: wszystkie.
CREATE FUNCTION user_data.readable_lists(viewer uuid, wanted uuid) RETURNS TABLE (list_id uuid, author text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    WITH near AS MATERIALIZED (SELECT id FROM user_data.circle(viewer) id),
    apart AS MATERIALIZED (SELECT b.blocked_id AS id FROM user_data.person_blocks b WHERE b.user_id = viewer UNION SELECT b.user_id FROM user_data.person_blocks b WHERE b.blocked_id = viewer)
    SELECT l.list_id, u.display_name FROM user_data.lists l JOIN identity.users u USING (user_id)
    WHERE (wanted IS NULL OR l.list_id = wanted) AND (l.user_id = viewer OR u.blocked_at IS NULL AND l.hidden IS DISTINCT FROM 'list' AND CASE l.visibility
        WHEN 'everyone' THEN l.user_id NOT IN (SELECT id FROM apart)
        WHEN 'friends' THEN l.user_id IN (SELECT id FROM near)
        ELSE false END)
$$;

-- Listy dla moderatora: tylko publiczne i tylko te, które ktoś zgłosił albo które już ukryto. Prywatnych i dla znajomych tu nie ma.
CREATE FUNCTION user_data.moderated_lists(wanted uuid) RETURNS TABLE (list_id uuid, author text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT l.list_id, u.display_name FROM user_data.lists l JOIN identity.users u USING (user_id)
    WHERE (wanted IS NULL OR l.list_id = wanted) AND l.visibility = 'everyone' AND (l.hidden IS NOT NULL OR EXISTS (SELECT FROM user_data.list_reports r WHERE r.list_id = l.list_id))
$$;

-- Tytuły listy po kolei. Ukryte w katalogu widzi tylko autor, a miejsca liczą się bez nich, żeby przerwa niczego nie zdradzała.
CREATE FUNCTION user_data.list_entries(wanted uuid, own boolean) RETURNS TABLE (media_id uuid, place integer, note text, type text, is_hidden boolean)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT t.media_id, (row_number() OVER (ORDER BY t.place, t.media_id))::integer, t.note, m.type, m.hidden_at IS NOT NULL
    FROM user_data.list_titles t JOIN catalog.media m USING (media_id)
    WHERE t.list_id = wanted AND (own OR m.hidden_at IS NULL) ORDER BY 2
$$;

-- Liczby i pierwsze okładki do kafelka listy.
CREATE FUNCTION user_data.list_faces(wanted uuid[], viewer uuid) RETURNS TABLE (list_id uuid, titles integer, saves integer, covers text[])
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT l.list_id,
        (SELECT count(*)::integer FROM user_data.list_titles t JOIN catalog.media m USING (media_id) WHERE t.list_id = l.list_id AND (l.user_id = viewer OR m.hidden_at IS NULL)),
        (SELECT count(*)::integer FROM user_data.list_saves s WHERE s.list_id = l.list_id),
        ARRAY(SELECT '/api/covers/' || m.cover_sha256 FROM user_data.list_titles t JOIN catalog.media m USING (media_id) JOIN catalog.covers c ON c.sha256 = m.cover_sha256 AND c.data IS NOT NULL
            WHERE t.list_id = l.list_id AND m.hidden_at IS NULL ORDER BY t.place, t.media_id LIMIT 4)
    FROM user_data.lists l WHERE l.list_id = ANY (wanted)
$$;

-- STATYSTYKI JEDNEJ OSOBY: liczone przy otwarciu, bez zapisywania czegokolwiek.

-- Obejrzane części z ostatnią znaną datą i długością. Ten sam odcinek zapisany raz numerem, a raz datą liczy się raz.
-- Długość pochodzi z pliku, który ta osoba obejrzała, albo z pliku, który widzi. Plik z kilkoma odcinkami dzieli się po równo. Długość filmu zna katalog.
CREATE FUNCTION user_data.seen_parts(viewer uuid) RETURNS TABLE (media_id uuid, part text, played_at timestamptz, minutes double precision)
LANGUAGE sql STABLE SECURITY DEFINER ROWS 10000 SET search_path = '' SET jit = off
AS $$
    WITH mine AS MATERIALIZED (SELECT w.media_id, w.part, w.played_at FROM user_data.watched w WHERE w.user_id = viewer),
    dated AS MATERIALIZED (
        SELECT e.media_id, availability.day_part(e.air_date) AS part, min(e.season_number || 'x' || e.episode_number) AS number
        FROM catalog.known_episodes e WHERE e.air_date IS NOT NULL AND e.media_id IN (SELECT m.media_id FROM mine m WHERE m.part LIKE '@%')
        GROUP BY 1, 2 HAVING count(*) = 1
    ), files AS (
        SELECT w.instance_id, w.copy_id FROM user_data.watch_states w WHERE w.user_id = viewer AND w.seen AND w.media_id IS NOT NULL
        UNION
        SELECT v.instance_id, v.copy_id FROM availability.visible_copies(viewer) v
        WHERE v.media_id IN (SELECT k.media_id FROM user_data.watch_marks k WHERE k.user_id = viewer AND k.watched AND k.part <> '')
    ), lengths AS MATERIALIZED (
        SELECT c.media_id, p.part, max(coalesce(nullif(c.duration_seconds, 0) / 60.0, nullif(c.runtime_minutes, 0)) / cardinality(x.parts)) AS minutes
        FROM files f JOIN availability.copies c USING (instance_id, copy_id)
        CROSS JOIN LATERAL (SELECT availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id) AS parts) x
        CROSS JOIN LATERAL unnest(x.parts) p(part) WHERE c.type IN ('movie', 'episode') GROUP BY 1, 2
    )
    SELECT m.media_id, coalesce(d.number, m.part), max(m.played_at), max(l.minutes)::double precision
    FROM mine m LEFT JOIN dated d ON d.media_id = m.media_id AND d.part = m.part LEFT JOIN lengths l ON l.media_id = m.media_id AND l.part = m.part
    GROUP BY 1, 2
$$;

-- NIEOBEJRZANE NA SERWERZE

CREATE INDEX watch_states_touched ON user_data.watch_states (instance_id, media_id) WHERE seen OR progress IS NOT NULL;

-- Tytuły, które ktokolwiek zaczął na tym właśnie serwerze. Tylko „ktoś”: bez liczby, osoby, daty i odcinka, i nic z innych serwerów.
CREATE FUNCTION user_data.touched_titles(servers uuid[]) RETURNS TABLE (instance_id uuid, media_id uuid)
LANGUAGE sql STABLE SECURITY DEFINER ROWS 5000 SET search_path = ''
AS $$
    SELECT t.instance_id, t.media_id FROM (SELECT DISTINCT c.instance_id, c.media_id FROM availability.copies c
        WHERE c.instance_id = ANY (servers) AND c.media_id IS NOT NULL AND c.removed_at IS NULL) t
    WHERE EXISTS (SELECT FROM user_data.watch_states w WHERE w.instance_id = t.instance_id AND w.media_id = t.media_id AND (w.seen OR w.progress IS NOT NULL))
$$;

-- Na ilu kontach opiera się słowo „nikt”. reporting: połączone konta, z których przyszła już historia.
CREATE FUNCTION user_data.linked_counts(servers uuid[]) RETURNS TABLE (instance_id uuid, linked integer, reporting integer)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT s.id, count(l.link_id)::integer, count(l.link_id) FILTER (WHERE l.history_revision > 0)::integer
    FROM unnest(servers) s(id) LEFT JOIN user_data.links l ON l.instance_id = s.id AND l.user_id IS NOT NULL AND l.ended_at IS NULL GROUP BY s.id
$$;

-- POWIADOMIENIA

ALTER TABLE user_data.notices ADD COLUMN list_id uuid REFERENCES user_data.lists ON DELETE CASCADE,
    DROP CONSTRAINT notices_kind_check, ADD CONSTRAINT notices_kind_check CHECK (kind IN ('request_accepted', 'request_rejected', 'request_done', 'watchlist', 'linked',
        'new_request', 'moderation', 'server_silent', 'backup_failed', 'friend_invited', 'group_invited', 'vote_started', 'vote_ended', 'premiere', 'tracked_here', 'date_moved', 'list_hidden', 'list_shown', 'list_reported'));
CREATE INDEX notices_list ON user_data.notices (list_id) WHERE list_id IS NOT NULL;

-- Bez zmian poza listami.
DROP FUNCTION user_data.notice_rows(uuid);
CREATE FUNCTION user_data.notice_rows(person uuid) RETURNS TABLE (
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
        WHEN n.kind IN ('premiere', 'date_moved') THEN w.title_en IS NOT NULL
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

-- Do autora. Treści listy ani powodu tu nie ma, bo są na samej liście.
CREATE FUNCTION user_data.notify_list(person uuid, what text, about uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    DELETE FROM user_data.notices n WHERE n.user_id = person AND n.list_id = about AND n.kind IN ('list_hidden', 'list_shown');
    INSERT INTO user_data.notices (user_id, kind, list_id, batch) VALUES (person, what, about, gen_random_uuid());
$$;

-- Do moderatorów. Nieprzeczytane zgłoszenia zbierają się w jedno powiadomienie, a kolejne o tej samej liście nic nie dodaje.
CREATE FUNCTION user_data.notify_moderators(about uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    INSERT INTO user_data.notices (user_id, kind, list_id, batch)
    SELECT u.user_id, 'list_reported', about, coalesce((SELECT n.batch FROM user_data.notices n WHERE n.user_id = u.user_id AND n.kind = 'list_reported' AND n.read_at IS NULL LIMIT 1), gen_random_uuid())
    FROM identity.users u WHERE (u.is_moderator OR u.is_main_admin) AND u.blocked_at IS NULL
        AND NOT EXISTS (SELECT FROM user_data.notices n WHERE n.user_id = u.user_id AND n.kind = 'list_reported' AND n.list_id = about AND n.read_at IS NULL)
$$;

REVOKE EXECUTE ON FUNCTION user_data.readable_lists(uuid, uuid), user_data.moderated_lists(uuid), user_data.list_entries(uuid, boolean), user_data.list_faces(uuid[], uuid), user_data.seen_parts(uuid),
    user_data.touched_titles(uuid[]), user_data.linked_counts(uuid[]), user_data.notice_rows(uuid), user_data.notify_list(uuid, text, uuid), user_data.notify_moderators(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.readable_lists(uuid, uuid), user_data.moderated_lists(uuid), user_data.list_entries(uuid, boolean), user_data.list_faces(uuid[], uuid), user_data.seen_parts(uuid),
    user_data.touched_titles(uuid[]), user_data.linked_counts(uuid[]), user_data.notice_rows(uuid), user_data.notify_list(uuid, text, uuid), user_data.notify_moderators(uuid) TO filmodex_user_data;

-- Trzy funkcje bez zmian poza listami: usunięcie, połączenie i porządki tytułów spoza serwerów.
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

    -- Kolekcja, z której nie zostało nic.
    DELETE FROM user_data.tracks t WHERE t.collection_id IS NOT NULL AND NOT EXISTS (SELECT FROM catalog.vod_checks c WHERE c.collection_id = t.collection_id)
        AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.part_of = t.collection_id);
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
        AND NOT EXISTS (SELECT FROM user_data.vote_titles t WHERE t.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM user_data.tracks t WHERE t.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM user_data.list_titles t WHERE t.media_id = m.media_id)
        AND NOT EXISTS (SELECT FROM catalog.history h WHERE h.media_id = m.media_id);
END
$$;
