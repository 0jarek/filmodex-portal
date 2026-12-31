-- KALENDARZ PREMIER I ŚLEDZENIE
-- Premiera publiczna (kino, VOD, telewizja) i pojawienie się na serwerze to dwie osobne rzeczy, więc mają osobne zgody i osobne powiadomienia.

-- DATY

-- Daty z tej samej odpowiedzi TMDB, z której są serwisy VOD i ocena. Gdy ich termin minie albo tytuł dostanie inne ID, znikają razem z nią.
CREATE TABLE catalog.premieres (
    media_id uuid NOT NULL REFERENCES catalog.vod_checks ON DELETE CASCADE,
    -- release: data ze strony tytułu, przy której TMDB nie mówi, czego dotyczy. air: emisja odcinka.
    kind     text NOT NULL CHECK (kind IN ('cinema', 'digital', 'tv', 'release', 'air')),
    -- Kraj tej daty. NULL: najwcześniejsza na świecie, bo dla kraju z ustawień daty nie ma. Przy odcinkach zawsze NULL.
    country  text,
    season   integer NOT NULL DEFAULT 0 CHECK (season >= 0),
    episode  integer NOT NULL DEFAULT 0 CHECK (episode >= 0),
    -- Dzień, a nie chwila. Gdy znamy tylko rok albo miesiąc, day jest puste, więc nikt nie zrobi z niego 1 stycznia.
    day      date,
    month    integer CHECK (month BETWEEN 1 AND 12),
    year     integer NOT NULL CHECK (year BETWEEN 1800 AND 2200),
    PRIMARY KEY (media_id, kind, season, episode),
    CHECK (day IS NULL OR year = extract(year FROM day) AND month = extract(month FROM day))
);
CREATE INDEX premieres_day ON catalog.premieres (day);
CREATE INDEX episodes_day ON catalog.episodes (air_date) WHERE air_date IS NOT NULL;

-- Od kiedy znamy daty. NULL: ostatnia odpowiedź jeszcze ich nie miała, więc nie ma z czym porównać nowych.
ALTER TABLE catalog.vod_checks ADD COLUMN premieres_at timestamptz;
ALTER TABLE catalog.tvdb_checks ADD COLUMN dates_known boolean NOT NULL DEFAULT true;

-- Jedyne miejsce, które mówi, jaką datę pokazać. Lista odcinków z TVDB ma pierwszeństwo przed TMDB.
-- Oba źródła mogą numerować odcinki inaczej, więc data z TMDB tuż obok daty z TVDB to ten sam odcinek.
CREATE VIEW catalog.premiere_dates AS
SELECT p.media_id, p.kind, p.country, p.season, p.episode, p.day, p.month, p.year, 'tmdb' AS source
FROM catalog.premieres p
-- OFFSET 0: baza ma zacząć od dat z wybranego okresu, a dopiero potem sprawdzić tytuły. Sama wybierała odwrotnie, 10 razy wolniej.
CROSS JOIN LATERAL (SELECT FROM catalog.tmdb_titles x WHERE x.media_id = p.media_id OFFSET 0) t
WHERE p.kind <> 'air' OR NOT EXISTS (
    SELECT FROM catalog.known_episodes k WHERE k.media_id = p.media_id AND k.season_number > 0 AND k.air_date IS NOT NULL
        AND (k.season_number = p.season AND k.episode_number = p.episode OR k.air_date BETWEEN p.day - 3 AND p.day + 3))
UNION ALL
SELECT k.media_id, 'air', NULL, k.season_number, k.episode_number, k.air_date, extract(month FROM k.air_date)::integer, extract(year FROM k.air_date)::integer, 'tvdb'
FROM catalog.known_episodes k WHERE k.season_number > 0 AND k.air_date IS NOT NULL
UNION ALL
-- Część kolekcji, o którą portal jeszcze osobno nie pytał, ma datę z listy części.
SELECT m.media_id, 'release', NULL, 0, 0, m.released, extract(month FROM m.released)::integer, extract(year FROM m.released)::integer, 'tmdb'
FROM catalog.media m WHERE m.from_tmdb AND m.type = 'movie' AND m.released IS NOT NULL
    AND NOT EXISTS (SELECT FROM catalog.premieres p JOIN catalog.tmdb_titles USING (media_id) WHERE p.media_id = m.media_id)
UNION ALL
-- Zapowiedź, o której wiemy tylko, z którego jest roku.
SELECT m.media_id, 'release', NULL, 0, 0, NULL, NULL, m.year, 'portal'
FROM catalog.media m WHERE m.is_announcement AND m.year >= extract(year FROM now()) AND NOT (m.from_tmdb AND m.released IS NOT NULL)
    AND NOT EXISTS (SELECT FROM catalog.premieres p JOIN catalog.tmdb_titles USING (media_id) WHERE p.media_id = m.media_id);
GRANT SELECT ON catalog.premiere_dates TO filmodex_search;

-- Przesunięte daty tytułów, które ktoś śledzi. Wiersz żyje do najbliższego zbierania zdarzeń.
CREATE TABLE catalog.premiere_moves (
    media_id uuid NOT NULL REFERENCES catalog.media ON DELETE CASCADE,
    kind     text NOT NULL,
    season   integer NOT NULL,
    episode  integer NOT NULL,
    old_day  date NOT NULL,
    new_day  date NOT NULL,
    moved_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (media_id, kind, season, episode)
);

-- ŚLEDZENIE. Widzi je tylko ta osoba: nie ma go w dzienniku, statystykach ani w widoku administratora.

CREATE TABLE user_data.tracks (
    user_id       uuid NOT NULL,
    media_id      uuid,
    -- 0: cały tytuł.
    season        integer NOT NULL DEFAULT 0 CHECK (season >= 0),
    collection_id integer,
    -- Premiery publiczne, o których chce wiedzieć. air: emisja odcinków. Puste: o żadnej.
    kinds         text[] NOT NULL CHECK (kinds <@ '{cinema,digital,tv,air}'),
    -- Pojawienie się na jej serwerach.
    server        boolean NOT NULL,
    -- Serial: dopiero, gdy sezon jest cały. Inaczej każdy odcinek.
    whole         boolean NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now(),
    CHECK ((media_id IS NULL) <> (collection_id IS NULL)),
    CHECK (collection_id IS NULL OR season = 0)
);
CREATE UNIQUE INDEX tracks_title ON user_data.tracks (user_id, media_id, season) WHERE media_id IS NOT NULL;
CREATE UNIQUE INDEX tracks_collection ON user_data.tracks (user_id, collection_id) WHERE collection_id IS NOT NULL;
CREATE INDEX tracks_media ON user_data.tracks (media_id) WHERE media_id IS NOT NULL;
CREATE INDEX tracks_parts ON user_data.tracks (collection_id) WHERE collection_id IS NOT NULL;

ALTER TABLE user_data.preferences
    ADD COLUMN track_kinds  text[] NOT NULL DEFAULT '{cinema,digital,tv,air}' CHECK (track_kinds <@ '{cinema,digital,tv,air}'),
    ADD COLUMN track_server boolean NOT NULL DEFAULT true,
    ADD COLUMN track_whole  boolean NOT NULL DEFAULT false;

-- Co już powiedzieliśmy. Dzięki temu jedno zdarzenie daje jedno powiadomienie.
CREATE TABLE user_data.track_told (
    user_id  uuid NOT NULL,
    media_id uuid NOT NULL,
    event    text NOT NULL,
    day      date,
    told_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, media_id, event)
);
CREATE INDEX track_told_media ON user_data.track_told (media_id);

-- Prywatny adres kalendarza. W bazie jest tylko skrót, więc sam adres widać raz.
CREATE TABLE user_data.calendar_links (
    user_id    uuid PRIMARY KEY,
    token_hash bytea NOT NULL UNIQUE CHECK (length(token_hash) = 32),
    created_at timestamptz NOT NULL DEFAULT now()
);

-- Serwery, których zaległości nie są nowościami: po odtworzeniu kopii, po przerwie w pracy portalu i po długim milczeniu serwera.
-- Cisza trwa do pierwszego pełnego przebiegu po niej. until: co przyszło do tej chwili, to zaległości.
CREATE TABLE user_data.quiet_servers (
    instance_id uuid PRIMARY KEY REFERENCES availability.instances,
    since       timestamptz NOT NULL DEFAULT now(),
    until       timestamptz
);
CREATE TABLE user_data.tracking_state (
    only_row  boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    last_run  timestamptz NOT NULL DEFAULT now(),
    -- O premierach do tego dnia włącznie nie mówimy, bo mogliśmy już powiedzieć przed odtworzeniem kopii.
    quiet_day date
);
INSERT INTO user_data.tracking_state DEFAULT VALUES;

-- Kto co śledzi, razem z częściami śledzonych kolekcji. Własny wybór przy filmie jest ważniejszy niż ten z kolekcji.
CREATE FUNCTION user_data.tracked(person uuid) RETURNS TABLE (user_id uuid, media_id uuid, season integer, kinds text[], server boolean, whole boolean, since timestamptz, collection_id integer)
LANGUAGE sql STABLE SECURITY DEFINER ROWS 500 SET search_path = ''
AS $$
    SELECT t.user_id, t.media_id, t.season, t.kinds, t.server, t.whole, t.created_at, NULL::integer FROM user_data.tracks t
    WHERE t.media_id IS NOT NULL AND (person IS NULL OR t.user_id = person)
    UNION ALL
    SELECT t.user_id, c.media_id, 0, t.kinds, t.server, false, t.created_at, t.collection_id
    FROM user_data.tracks t JOIN LATERAL (
        SELECT x.media_id FROM catalog.tmdb_titles x WHERE x.collection_id = t.collection_id
        UNION SELECT m.media_id FROM catalog.media m WHERE m.from_tmdb AND m.part_of = t.collection_id
    ) c ON true
    WHERE t.collection_id IS NOT NULL AND (person IS NULL OR t.user_id = person)
        AND NOT EXISTS (SELECT FROM user_data.tracks own WHERE own.user_id = t.user_id AND own.media_id = c.media_id)
$$;

-- Czy ktokolwiek śledzi ten tytuł. Kto, tego worker nie wie i nie potrzebuje.
CREATE FUNCTION catalog.is_tracked(title uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT EXISTS (SELECT FROM user_data.tracks t WHERE t.media_id = title)
        OR EXISTS (SELECT FROM catalog.vod_checks c JOIN user_data.tracks t ON t.collection_id = c.collection_id WHERE c.media_id = title)
        OR EXISTS (SELECT FROM catalog.media m JOIN user_data.tracks t ON t.collection_id = m.part_of WHERE m.media_id = title)
$$;

-- Jak często pytać TMDB. Śledzony tytuł, w którym coś jeszcze będzie, co dwa dni. Części kolekcji, której nikt nie ma, co cztery tygodnie. Reszta co tydzień.
CREATE FUNCTION catalog.check_every(title uuid) RETURNS interval
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT CASE
        WHEN catalog.is_tracked(title) AND CASE m.type WHEN 'series' THEN m.series_status IS DISTINCT FROM 'ended'
            ELSE NOT EXISTS (SELECT FROM catalog.premieres p WHERE p.media_id = title AND (p.kind = 'digital' AND p.day < current_date - 7 OR p.day < current_date - 365)) END THEN interval '2 days'
        WHEN m.added_by = 'collection' THEN interval '28 days' ELSE interval '7 days' END
    FROM catalog.media m WHERE m.media_id = title
$$;

-- Tytuł, który ktoś właśnie zaczął śledzić, nie czeka na zwykły termin. Bez dat pytamy od razu, a z datami w ciągu dwóch dni.
CREATE FUNCTION user_data.hurry(titles uuid[]) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE catalog.vod_checks c SET next_check_at = least(c.next_check_at, now() + CASE WHEN c.premieres_at IS NULL THEN interval '0' ELSE random() * interval '2 days' END)
    WHERE c.media_id = ANY (titles) AND c.attempts = 0;
    UPDATE catalog.tvdb_checks c SET next_check_at = least(c.next_check_at, now() + random() * interval '4 days')
    WHERE c.media_id = ANY (titles) AND c.attempts = 0 AND c.next_check_at < 'infinity';
$$;

-- Daty, które portal teraz pokazuje, do porównania po zapisaniu nowych. NULL: nikt tego nie śledzi albo nie ma czego porównywać,
-- bo to pierwsze daty, inne ID, inny kraj albo dane z odtworzonej kopii.
CREATE FUNCTION catalog.shown_dates(title uuid, origin text) RETURNS jsonb
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT coalesce(jsonb_agg(jsonb_build_object('kind', d.kind, 'season', d.season, 'episode', d.episode, 'day', d.day)), '[]')
    FROM catalog.premiere_dates d WHERE d.media_id = title AND d.day IS NOT NULL
    HAVING catalog.is_tracked(title) AND CASE origin
        WHEN 'tmdb' THEN EXISTS (SELECT FROM catalog.vod v JOIN catalog.vod_checks c ON c.media_id = v.media_id AND c.lookup = v.lookup AND c.country = v.country WHERE v.media_id = title AND c.premieres_at IS NOT NULL)
        ELSE EXISTS (SELECT FROM catalog.tvdb t JOIN catalog.tvdb_checks c ON c.media_id = t.media_id AND c.lookup = t.lookup WHERE t.media_id = title AND c.found AND c.dates_known) END
$$;

-- Zapisuje, co się przesunęło. Poprawki dat, które dawno minęły, nikogo nie obchodzą.
CREATE FUNCTION catalog.note_moves(title uuid, shown jsonb) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    INSERT INTO catalog.premiere_moves AS m (media_id, kind, season, episode, old_day, new_day)
    SELECT title, d.kind, d.season, d.episode, s.day, d.day
    FROM jsonb_to_recordset(shown) s(kind text, season integer, episode integer, day date)
    JOIN catalog.premiere_dates d ON d.media_id = title AND d.kind = s.kind AND d.season = s.season AND d.episode = s.episode
    WHERE d.day <> s.day AND greatest(d.day, s.day) >= current_date
    -- Dwie zmiany przed zebraniem zdarzeń to dla tej osoby jedna.
    ON CONFLICT (media_id, kind, season, episode) DO UPDATE SET new_day = excluded.new_day, moved_at = now();
$$;

REVOKE EXECUTE ON FUNCTION user_data.tracked(uuid), catalog.is_tracked(uuid), catalog.check_every(uuid), user_data.hurry(uuid[]), catalog.shown_dates(uuid, text), catalog.note_moves(uuid, jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.is_tracked(uuid), catalog.check_every(uuid), catalog.shown_dates(uuid, text), catalog.note_moves(uuid, jsonb) TO filmodex_catalog;
GRANT EXECUTE ON FUNCTION user_data.tracked(uuid), user_data.hurry(uuid[]) TO filmodex_user_data;

-- Seriale, które ta osoba ogląda, które trwają i których nie śledzi. Portal tylko proponuje.
CREATE FUNCTION user_data.worth_tracking(viewer uuid) RETURNS SETOF uuid
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT s.media_id FROM (
        SELECT w.media_id, w.seen_at AS at FROM user_data.watched w WHERE w.user_id = viewer
        UNION ALL SELECT p.media_id, p.progress_at FROM user_data.in_progress p WHERE p.user_id = viewer
    ) s JOIN catalog.media m ON m.media_id = s.media_id AND m.type = 'series' AND m.hidden_at IS NULL
        -- Serwer nie zawsze wie, że serial trwa. Znana data następnego odcinka też to mówi.
        AND (m.series_status = 'continuing' OR EXISTS (SELECT FROM catalog.premiere_dates d WHERE d.media_id = m.media_id AND d.day >= current_date))
    WHERE NOT EXISTS (SELECT FROM user_data.tracks t WHERE t.user_id = viewer AND t.media_id = s.media_id)
        AND NOT EXISTS (SELECT FROM user_data.taste t WHERE t.user_id = viewer AND t.media_id = s.media_id AND t.kind = 'no')
    GROUP BY s.media_id HAVING max(s.at) > now() - interval '180 days' ORDER BY max(s.at) DESC LIMIT 12
$$;

-- POWIADOMIENIA

ALTER TABLE user_data.notices
    ADD COLUMN season      integer,
    ADD COLUMN episode     integer,
    ADD COLUMN episode_end integer,
    ADD COLUMN amount      integer,
    ADD COLUMN premiere    text,
    ADD COLUMN day         date,
    ADD COLUMN old_day     date,
    DROP CONSTRAINT notices_kind_check, ADD CONSTRAINT notices_kind_check CHECK (kind IN ('request_accepted', 'request_rejected', 'request_done', 'watchlist', 'linked',
        'new_request', 'moderation', 'server_silent', 'backup_failed', 'friend_invited', 'group_invited', 'vote_started', 'vote_ended', 'premiere', 'tracked_here', 'date_moved'));
ALTER TABLE user_data.mail_preferences DROP CONSTRAINT mail_preferences_topics_check,
    ADD CONSTRAINT mail_preferences_topics_check CHECK (topics <@ '{requests,watchlist,tracking,linked,groups,new_requests,moderation,servers,backups}');

CREATE OR REPLACE FUNCTION user_data.topic(kind text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE WHEN kind LIKE 'request\_%' THEN 'requests' WHEN kind = 'new_request' THEN 'new_requests' WHEN kind = 'server_silent' THEN 'servers'
    WHEN kind = 'backup_failed' THEN 'backups' WHEN kind IN ('friend_invited', 'group_invited', 'vote_started', 'vote_ended') THEN 'groups'
    WHEN kind IN ('premiere', 'tracked_here', 'date_moved') THEN 'tracking' ELSE kind END;

CREATE INDEX notices_unset ON user_data.notices (batch) WHERE batch = '00000000-0000-0000-0000-000000000000';

-- Bez zmian poza nowymi rodzajami i kolumnami.
DROP FUNCTION user_data.notice_rows(uuid);
CREATE FUNCTION user_data.notice_rows(person uuid) RETURNS TABLE (
    notice_id uuid, batch uuid, kind text, created_at timestamptz, read_at timestamptz, mail_id uuid, happened_at timestamptz, instance_id uuid, server text,
    request_id uuid, media_id uuid, title_pl text, title_en text, year integer, imdb_id text, tmdb_id integer, seasons integer[], reason text, amount integer,
    season integer, episode integer, episode_end integer, premiere text, day date, old_day date)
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
        n.season, n.episode, n.episode_end, n.premiere, n.day, n.old_day
    -- Starszych niż 5000 ostatnich nie liczymy: dzwonek jest na każdej stronie.
    FROM (SELECT * FROM user_data.notices WHERE user_id = person ORDER BY created_at DESC LIMIT 5000) n CROSS JOIN me
    LEFT JOIN availability.instances i ON i.instance_id = n.instance_id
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
        ELSE false END
$$;
DROP FUNCTION availability.mail_notices(uuid, text);
CREATE FUNCTION availability.mail_notices(mail uuid, recipient text) RETURNS TABLE (
    kind text, server text, title_pl text, title_en text, year integer, imdb_id text, tmdb_id integer, seasons integer[], reason text, amount integer, happened_at timestamptz,
    season integer, episode integer, episode_end integer, premiere text, day date, old_day date)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT n.kind, n.server, n.title_pl, n.title_en, n.year, n.imdb_id, n.tmdb_id, n.seasons, n.reason, n.amount, n.happened_at,
        n.season, n.episode, n.episode_end, n.premiere, n.day, n.old_day
    FROM user_data.notice_mails m
    JOIN identity.users u ON u.user_id = m.user_id AND u.email = recipient AND u.blocked_at IS NULL AND u.email_verified_at IS NOT NULL
    LEFT JOIN user_data.mail_preferences p ON p.user_id = m.user_id
    CROSS JOIN LATERAL user_data.notice_rows(m.user_id) n
    WHERE m.mail_id = mail AND n.mail_id = mail AND p.stopped_at IS NULL AND user_data.topic(n.kind) = ANY (coalesce(p.topics, '{requests}'))
    ORDER BY n.created_at, n.notice_id
$$;
GRANT EXECUTE ON FUNCTION user_data.notice_rows(uuid) TO filmodex_user_data;
GRANT EXECUTE ON FUNCTION availability.mail_notices(uuid, text) TO filmodex_availability;

-- ZDARZENIA

-- Od kiedy pliki z tego serwera są nowościami. NULL: na razie żadne, bo nie skończył się pierwszy import albo trwa cisza.
CREATE FUNCTION user_data.news_from(instance uuid) RETURNS timestamptz
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT greatest(coalesce(i.initialized_at, '-infinity'), coalesce(q.until, '-infinity'))
    FROM availability.instances i LEFT JOIN user_data.quiet_servers q USING (instance_id)
    WHERE i.instance_id = instance AND i.is_initialized AND (q.instance_id IS NULL OR q.until IS NOT NULL)
$$;

-- Import w toku: część plików jeszcze czeka, więc zdarzenia z tego serwera zbierzemy za chwilę, wszystkie naraz.
CREATE FUNCTION user_data.is_busy(instance uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$ SELECT EXISTS (SELECT FROM availability.sync_jobs j WHERE j.instance_id = instance AND j.status IN ('queued', 'processing')) $$;

-- servers: serwery, które milczą od ponad tygodnia. NULL: wszystkie.
CREATE FUNCTION user_data.quiet(servers uuid[]) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    INSERT INTO user_data.quiet_servers (instance_id) SELECT i.instance_id FROM availability.instances i WHERE servers IS NULL OR i.instance_id = ANY (servers)
    ON CONFLICT (instance_id) DO UPDATE SET since = now(), until = NULL
$$;

-- Czy na serwerach tej osoby jest cały sezon. Bez listy odcinków porównujemy z liczbą z TMDB, a bez obu nie wiemy.
CREATE FUNCTION user_data.season_complete(person uuid, title uuid, number integer) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    WITH files AS MATERIALIZED (
        SELECT DISTINCT p.part FROM availability.visible_copies(person) v JOIN availability.copies c USING (instance_id, copy_id)
        CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) p(part)
        WHERE v.media_id = title AND c.type = 'episode'
    ), known AS (
        SELECT count(*) AS total, count(*) FILTER (WHERE number || 'x' || k.episode_number IN (SELECT part FROM files) OR availability.day_part(k.air_date) IN (SELECT part FROM files)) AS here
        FROM catalog.known_episodes k WHERE k.media_id = title AND k.season_number = number
    ), counted AS (
        SELECT coalesce(max((x->>'episodes')::integer), 0) AS total FROM catalog.vod v CROSS JOIN LATERAL jsonb_array_elements(v.season_list) x WHERE v.media_id = title AND (x->>'number')::integer = number
    )
    SELECT CASE WHEN known.total > 0 THEN known.here = known.total AND known.total >= counted.total
        ELSE counted.total > 0 AND (SELECT count(*) FROM files WHERE part LIKE number || 'x%') >= counted.total END
    FROM known, counted
$$;

-- Zamienia zdarzenia śledzonych tytułów na powiadomienia. at jest po to, żeby dało się sprawdzić każdą porę i strefę.
CREATE FUNCTION user_data.collect_tracking(at timestamptz) RETURNS void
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

    UPDATE user_data.notices n SET batch = b.batch FROM (
        SELECT p.user_id, p.kind, coalesce((SELECT o.batch FROM user_data.notices o WHERE o.user_id = p.user_id AND o.kind = p.kind AND o.read_at IS NULL AND o.batch <> unset
            AND o.created_at > now() - interval '1 day' ORDER BY o.created_at DESC LIMIT 1), gen_random_uuid()) AS batch
        FROM (SELECT DISTINCT o.user_id, o.kind FROM user_data.notices o WHERE o.batch = unset) p
    ) b WHERE n.batch = unset AND n.user_id = b.user_id AND n.kind = b.kind;
END
$$;

-- Zmiany: serwer w trakcie importu czeka, zaległości nie są nowościami, a jedno pojawienie się tytułu to jedno powiadomienie.
CREATE OR REPLACE FUNCTION user_data.collect_events() RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
BEGIN
    IF NOT pg_try_advisory_xact_lock(7311592041) THEN RETURN false; END IF;

    -- Portal nie działał od tygodnia albo dłużej: to, co teraz przyjdzie, uzbierało się przez ten czas.
    IF (SELECT s.last_run < now() - interval '7 days' FROM user_data.tracking_state s) THEN PERFORM user_data.quiet(NULL); END IF;
    UPDATE user_data.tracking_state SET last_run = now() WHERE last_run < now() - interval '10 minutes';
    UPDATE user_data.quiet_servers q SET until = now() FROM availability.instances i WHERE i.instance_id = q.instance_id AND q.until IS NULL AND i.last_sync_at > q.since AND NOT user_data.is_busy(q.instance_id);
    DELETE FROM user_data.quiet_servers WHERE until < now() - interval '30 days';

    UPDATE user_data.requests r SET state = 'done', changed_at = now()
    FROM catalog.asked t, availability.instances i
    WHERE r.state IN ('new', 'accepted') AND t.asked_id = r.asked_id AND t.type = r.type AND i.instance_id = r.instance_id AND i.is_active AND NOT user_data.is_busy(i.instance_id)
        AND EXISTS (SELECT FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
            WHERE c.instance_id = r.instance_id AND c.media_id = t.media_id AND c.removed_at IS NULL AND c.type <> 'series')
        AND NOT EXISTS (SELECT FROM unnest(r.seasons) s(number) WHERE NOT availability.season_here(r.instance_id, t.media_id, s.number,
            (SELECT (x->>'aired')::integer FROM jsonb_array_elements(t.seasons) x WHERE (x->>'number')::integer = s.number)));

    WITH here AS (
        SELECT w.user_id, w.media_id, min(greatest(c.first_seen_at, a.created_at)) AS since,
            min(greatest(c.first_seen_at, a.created_at)) FILTER (WHERE greatest(c.first_seen_at, a.created_at) > user_data.news_from(i.instance_id)) AS news
        FROM user_data.watchlist w
        JOIN availability.user_assignments a USING (user_id)
        JOIN availability.instances i ON i.instance_id = a.instance_id AND i.is_active AND i.access_mode = 'assigned' AND NOT user_data.is_busy(i.instance_id)
        JOIN availability.copies c ON c.instance_id = a.instance_id AND c.media_id = w.media_id AND c.removed_at IS NULL AND c.type <> 'series'
        JOIN availability.libraries l ON l.instance_id = c.instance_id AND l.library_id = c.library_id
        JOIN catalog.media m ON m.media_id = w.media_id AND m.hidden_at IS NULL
        WHERE w.noticed_at IS NULL GROUP BY w.user_id, w.media_id
    ), noticed AS (
        UPDATE user_data.watchlist w SET noticed_at = now() FROM here h
        WHERE w.user_id = h.user_id AND w.media_id = h.media_id AND w.noticed_at IS NULL AND h.since > w.added_at
        RETURNING w.user_id, w.media_id, h.since = h.news AS is_news
    ), batches AS MATERIALIZED (
        SELECT p.user_id, coalesce((SELECT n.batch FROM user_data.notices n WHERE n.user_id = p.user_id AND n.kind = 'watchlist' AND n.read_at IS NULL
            AND n.created_at > now() - interval '1 day' ORDER BY n.created_at DESC LIMIT 1), gen_random_uuid()) AS batch
        FROM (SELECT DISTINCT user_id FROM noticed WHERE is_news) p
    )
    INSERT INTO user_data.notices (user_id, kind, media_id, batch) SELECT user_id, 'watchlist', media_id, batch FROM noticed w JOIN batches USING (user_id) WHERE is_news
        AND NOT EXISTS (SELECT FROM user_data.notices n JOIN user_data.requests q ON q.request_id = n.request_id JOIN catalog.asked k ON k.asked_id = q.asked_id
            WHERE n.user_id = w.user_id AND n.kind = 'request_done' AND n.created_at = now() AND k.media_id = w.media_id);

    PERFORM user_data.collect_tracking(now());

    -- Najwyżej jedno nieprzeczytane. Liczbę liczymy dopiero przy odczycie.
    PERFORM user_data.notify(u.user_id, 'moderation', NULL, NULL, NULL, NULL)
    FROM identity.users u CROSS JOIN (
        SELECT max(c.first_seen_at) AS newest FROM availability.copies c JOIN availability.instances i USING (instance_id)
        WHERE c.media_id IS NULL AND c.removed_at IS NULL AND c.type <> 'episode' AND c.pending_reason <> 'ignored'
            AND i.is_active AND i.is_initialized AND c.first_seen_at > coalesce(i.initialized_at, '-infinity')
    ) pending
    LEFT JOIN LATERAL (
        SELECT n.read_at, greatest(n.created_at, n.read_at) AS at FROM user_data.notices n WHERE n.user_id = u.user_id AND n.kind = 'moderation' ORDER BY n.created_at DESC LIMIT 1
    ) last ON true
    WHERE (u.is_main_admin OR u.is_moderator) AND u.blocked_at IS NULL AND pending.newest IS NOT NULL
        AND (last.at IS NULL OR last.read_at IS NOT NULL AND pending.newest > last.at);
    RETURN true;
END
$$;

CREATE OR REPLACE FUNCTION user_data.request_changed() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM user_data.notify(p.user_id, 'request_' || NEW.state, NEW.instance_id, NEW.request_id, NULL, NULL)
    FROM user_data.request_people p JOIN availability.user_assignments a ON a.user_id = p.user_id AND a.instance_id = NEW.instance_id
    WHERE p.request_id = NEW.request_id
        -- Pierwszy import serwera nic nie wysyła.
        AND (NEW.state <> 'done' OR EXISTS (
            SELECT FROM catalog.asked t JOIN availability.copies c ON c.instance_id = NEW.instance_id AND c.media_id = t.media_id
            JOIN availability.instances i ON i.instance_id = c.instance_id
            WHERE t.asked_id = NEW.asked_id AND c.removed_at IS NULL AND c.type <> 'series' AND c.first_seen_at > user_data.news_from(i.instance_id)));
    RETURN NULL;
END
$$;

-- Trzy funkcje bez zmian poza śledzeniem: usunięcie, połączenie i porządki tytułów spoza serwerów.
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
        AND NOT EXISTS (SELECT FROM catalog.history h WHERE h.media_id = m.media_id);
END
$$;

CREATE FUNCTION user_data.tidy_tracking() RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$ DELETE FROM user_data.track_told WHERE told_at <= now() - interval '90 days' $$;

REVOKE EXECUTE ON FUNCTION user_data.worth_tracking(uuid), user_data.news_from(uuid), user_data.is_busy(uuid), user_data.quiet(uuid[]), user_data.season_complete(uuid, uuid, integer),
    user_data.collect_tracking(timestamptz), user_data.tidy_tracking() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.worth_tracking(uuid), user_data.quiet(uuid[]), user_data.collect_tracking(timestamptz), user_data.tidy_tracking() TO filmodex_user_data;
