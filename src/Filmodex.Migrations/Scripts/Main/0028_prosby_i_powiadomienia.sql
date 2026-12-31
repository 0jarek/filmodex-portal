-- PROŚBY O TYTUŁ I POWIADOMIENIA

-- TYTUŁY, O KTÓRE KTOŚ PYTA. Są w katalogu, bo sprawdza je worker, a on nie zna osób ani próśb.

CREATE TABLE catalog.asked_titles (
    asked_id       uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    -- NULL: link do IMDb, którego jeszcze nikt nie sprawdził, więc nie wiadomo, czy to film.
    type           text CHECK (type IN ('movie', 'series')),
    tmdb_id        integer CHECK (tmdb_id > 0),
    imdb_id        text CHECK (imdb_id ~ '^tt[0-9]{7,10}$' AND imdb_id !~ '\n'),
    -- Link do IMDb okazał się tytułem, który już tu jest.
    same_as        uuid REFERENCES catalog.asked_titles ON DELETE CASCADE,
    used_at        timestamptz NOT NULL DEFAULT now(),
    -- Ktoś czeka na dane. NULL, gdy nie ma o co pytać.
    wanted_at      timestamptz,
    next_try_at    timestamptz NOT NULL DEFAULT now(),
    attempts       integer NOT NULL DEFAULT 0,
    checked_at     timestamptz,
    found          boolean NOT NULL DEFAULT false,
    title_pl       text,
    title_en       text,
    year           integer,
    -- [{"number": 1, "episodes": 10, "aired": 10}], bez odcinków specjalnych.
    seasons        jsonb NOT NULL DEFAULT '[]',
    poster         bytea,
    poster_path    text CHECK (poster_path ~ '^/[A-Za-z0-9]{1,64}\.(jpg|png)$' AND poster_path !~ '\n'),
    poster_at      timestamptz,
    poster_next_at timestamptz,
    poster_tries   integer NOT NULL DEFAULT 0,
    CHECK (tmdb_id IS NOT NULL AND type IS NOT NULL OR tmdb_id IS NULL AND imdb_id IS NOT NULL),
    CHECK ((poster IS NULL) = (poster_at IS NULL))
);
ALTER TABLE catalog.asked_titles ALTER COLUMN poster SET STORAGE EXTERNAL;
CREATE UNIQUE INDEX asked_titles_tmdb ON catalog.asked_titles (type, tmdb_id) WHERE tmdb_id IS NOT NULL;
CREATE UNIQUE INDEX asked_titles_imdb ON catalog.asked_titles (imdb_id) WHERE tmdb_id IS NULL;
CREATE INDEX asked_titles_wanted ON catalog.asked_titles (wanted_at) WHERE wanted_at IS NOT NULL;
CREATE INDEX asked_titles_poster ON catalog.asked_titles (poster_next_at) WHERE poster_next_at IS NOT NULL;

-- Tytuł razem z tym, co wie o nim katalog. Dane z TMDB, tak jak wszędzie, tylko przy włączonym TMDB i najwyżej 180 dni.
CREATE VIEW catalog.asked AS
SELECT a.asked_id, coalesce(m.type, t.type) AS type, t.tmdb_id, coalesce(t.imdb_id, a.imdb_id) AS imdb_id, m.media_id,
    t.wanted_at IS NOT NULL AND s.may_ask AS waiting, t.poster_next_at IS NOT NULL AND s.may_ask AS poster_waiting, live.checked_at IS NOT NULL AS checked, coalesce(live.found, false) AS found,
    coalesce(m.title_pl, live.title_pl) AS title_pl, coalesce(m.title_en, live.title_en) AS title_en, coalesce(m.year, live.year) AS year,
    coalesce(live.seasons, '[]') AS seasons, m.cover, live.poster_at, t.asked_id AS poster_id
FROM catalog.asked_titles a
JOIN catalog.asked_titles t ON t.asked_id = coalesce(a.same_as, a.asked_id)
-- Krótkiej przerwy po błędzie nie traktujemy jak wyłączenia.
CROSS JOIN (SELECT enabled AND NOT paused AND coalesce(paused_until <= now() + interval '1 minute', true) AS may_ask FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN LATERAL (
    SELECT t.checked_at, t.found, t.title_pl, t.title_en, t.year, t.seasons, t.poster_at
    WHERE t.checked_at > now() - interval '180 days' AND (SELECT enabled FROM catalog.vod_settings LIMIT 1)
) live ON true
LEFT JOIN LATERAL (
    SELECT m.media_id, m.type, m.year,
        (SELECT title FROM catalog.media_titles x WHERE x.media_id = m.media_id ORDER BY language = 'pl' DESC, language = 'en' DESC, language LIMIT 1) AS title_pl,
        (SELECT title FROM catalog.media_titles x WHERE x.media_id = m.media_id ORDER BY language = 'en' DESC, language LIMIT 1) AS title_en,
        (SELECT c.sha256 FROM catalog.covers c WHERE c.sha256 = m.cover_sha256 AND c.data IS NOT NULL) AS cover
    FROM catalog.external_ids e JOIN catalog.media m USING (media_id)
    WHERE m.hidden_at IS NULL AND (t.type IS NULL OR e.type = t.type)
        AND (e.provider = 'tmdb' AND e.value = t.tmdb_id::text OR e.provider = 'imdb' AND e.value = coalesce(t.imdb_id, a.imdb_id))
    ORDER BY e.provider = 'tmdb' DESC LIMIT 1
) m ON true;

CREATE VIEW catalog.asked_posters AS
SELECT asked_id, poster AS data FROM catalog.asked_titles
WHERE poster_at > now() - interval '180 days' AND (SELECT enabled FROM catalog.vod_settings LIMIT 1);
GRANT SELECT ON catalog.asked, catalog.asked_posters TO filmodex_search;

-- Czy na serwerze są wyemitowane odcinki sezonu. Najpierw liczy się lista z TVDB, potem liczba z TMDB, a bez obu wystarczy jakikolwiek odcinek.
CREATE FUNCTION availability.season_here(instance uuid, title uuid, season integer, aired integer) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    WITH files AS MATERIALIZED (
        SELECT c.season_number, c.episode_number AS first, CASE WHEN c.episode_number_end > c.episode_number THEN least(c.episode_number_end, c.episode_number + 99) ELSE c.episode_number END AS last, c.air_date
        FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
        WHERE c.instance_id = instance AND c.media_id = title AND c.type = 'episode' AND c.removed_at IS NULL
    ), known AS (
        SELECT e.episode_number, e.air_date FROM catalog.known_episodes e
        WHERE e.media_id = title AND e.season_number = season AND e.air_date < (now() AT TIME ZONE 'UTC')::date
    ), listed AS (
        SELECT count(*) AS total, count(*) FILTER (WHERE EXISTS (SELECT FROM files f WHERE f.season_number = season AND k.episode_number BETWEEN f.first AND f.last
            OR f.first IS NULL AND f.air_date = k.air_date)) AS here FROM known k
    ), numbered AS (SELECT count(DISTINCT n) AS here FROM files f CROSS JOIN LATERAL generate_series(f.first, f.last) n WHERE f.season_number = season)
    SELECT CASE WHEN listed.total > 0 THEN listed.here = listed.total
        ELSE numbered.here >= greatest(1, aired) OR coalesce(aired, 0) = 0 AND EXISTS (SELECT FROM files WHERE season_number = season) END
    FROM listed, numbered
$$;
GRANT EXECUTE ON FUNCTION availability.season_here(uuid, uuid, integer, integer) TO filmodex_search;

-- PROŚBY

CREATE TABLE user_data.requests (
    request_id  uuid PRIMARY KEY DEFAULT uuidv7(),
    instance_id uuid NOT NULL,
    -- catalog.asked_titles
    asked_id    uuid NOT NULL,
    type        text NOT NULL CHECK (type IN ('movie', 'series')),
    -- Rosnąco. Puste: cały tytuł.
    seasons     integer[] NOT NULL DEFAULT '{}',
    state       text NOT NULL DEFAULT 'new' CHECK (state IN ('new', 'accepted', 'rejected', 'done')),
    reason      text CHECK (length(reason) <= 500),
    created_at  timestamptz NOT NULL DEFAULT now(),
    changed_at  timestamptz NOT NULL DEFAULT now(),
    CHECK (type = 'series' OR seasons = '{}'),
    CHECK (state = 'rejected' OR reason IS NULL)
);
-- Ta sama prośba kilku osób to jeden wpis, także gdy proszą w tej samej chwili.
CREATE UNIQUE INDEX requests_open ON user_data.requests (instance_id, asked_id, type, seasons) WHERE state IN ('new', 'accepted');
CREATE INDEX requests_listed ON user_data.requests (instance_id, state, created_at);

CREATE TABLE user_data.request_people (
    request_id uuid NOT NULL REFERENCES user_data.requests ON DELETE CASCADE,
    user_id    uuid NOT NULL,
    added_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (request_id, user_id)
);
CREATE INDEX request_people_user ON user_data.request_people (user_id);

CREATE TABLE user_data.request_settings (
    only_row boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    max_open integer NOT NULL DEFAULT 10 CHECK (max_open BETWEEN 1 AND 100)
);
INSERT INTO user_data.request_settings DEFAULT VALUES;

-- Prośba, której już nikt nie chce, znika. Drugie polecenie widzi osobę, która dołączyła w tej samej chwili.
CREATE FUNCTION user_data.request_left() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM FROM user_data.requests r WHERE r.request_id = OLD.request_id FOR UPDATE;
    DELETE FROM user_data.requests r WHERE r.request_id = OLD.request_id
        AND NOT EXISTS (SELECT FROM user_data.request_people p WHERE p.request_id = r.request_id);
    RETURN NULL;
END
$$;
CREATE TRIGGER request_left AFTER DELETE ON user_data.request_people FOR EACH ROW EXECUTE FUNCTION user_data.request_left();

-- POWIADOMIENIA

-- Jeden wiersz to jedno zdarzenie. Kilka podobnych z jednego czasu ma wspólny numer batch i widać je jako jedno powiadomienie.
CREATE TABLE user_data.notices (
    notice_id   uuid PRIMARY KEY DEFAULT uuidv7(),
    user_id     uuid NOT NULL,
    kind        text NOT NULL CHECK (kind IN ('request_accepted', 'request_rejected', 'request_done', 'watchlist', 'linked',
        'new_request', 'moderation', 'server_silent', 'backup_failed')),
    batch       uuid NOT NULL,
    instance_id uuid,
    request_id  uuid REFERENCES user_data.requests ON DELETE CASCADE,
    media_id    uuid,
    -- Ostatni kontakt z serwerem.
    happened_at timestamptz,
    created_at  timestamptz NOT NULL DEFAULT now(),
    read_at     timestamptz,
    -- Może jeszcze trafić do maila.
    mail_waits  boolean NOT NULL DEFAULT true,
    mail_id     uuid
);
CREATE INDEX notices_user ON user_data.notices (user_id, created_at DESC);
CREATE INDEX notices_request ON user_data.notices (request_id);
CREATE INDEX notices_waiting ON user_data.notices (user_id) WHERE mail_waits;
CREATE INDEX notices_mail ON user_data.notices (mail_id) WHERE mail_id IS NOT NULL;

-- O czym ktoś chce maile. Bez wiersza obowiązują wartości domyślne.
CREATE TABLE user_data.mail_preferences (
    user_id    uuid PRIMARY KEY,
    topics     text[] NOT NULL DEFAULT '{requests}' CHECK (topics <@ '{requests,watchlist,linked,new_requests,moderation,servers,backups}'),
    daily      boolean NOT NULL DEFAULT false,
    time_zone  text NOT NULL DEFAULT 'Europe/Warsaw',
    language   text NOT NULL DEFAULT 'pl' CHECK (language IN ('pl', 'en')),
    -- Wyłączone linkiem z maila. Wybór tematów zostaje, więc da się to cofnąć.
    stopped_at timestamptz,
    -- Do linku wyłączającego. Nic innego nie umożliwia.
    token      uuid NOT NULL UNIQUE DEFAULT gen_random_uuid()
);
-- Główni administratorzy dostawali dotąd maile o nieudanych kopiach, więc dostają je dalej.
INSERT INTO user_data.mail_preferences (user_id, topics)
SELECT user_id, '{requests,backups}' FROM identity.users WHERE is_main_admin;

CREATE TABLE user_data.notice_mails (
    mail_id    uuid PRIMARY KEY,
    user_id    uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    -- NULL: jeszcze nie przekazany do kolejki poczty.
    queued_at  timestamptz
);
CREATE INDEX notice_mails_user ON user_data.notice_mails (user_id, created_at DESC);

CREATE FUNCTION user_data.topic(kind text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE WHEN kind LIKE 'request\_%' THEN 'requests' WHEN kind = 'new_request' THEN 'new_requests' WHEN kind = 'server_silent' THEN 'servers'
    WHEN kind = 'backup_failed' THEN 'backups' ELSE kind END;

-- Dopisuje zdarzenie do nieprzeczytanego powiadomienia tego samego rodzaju z ostatniej doby albo zaczyna nowe.
CREATE FUNCTION user_data.notify(person uuid, what text, instance uuid, request uuid, title uuid, happened timestamptz) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    INSERT INTO user_data.notices (user_id, kind, instance_id, request_id, media_id, happened_at, batch)
    VALUES (person, what, instance, request, title, happened, coalesce((
        SELECT n.batch FROM user_data.notices n WHERE n.user_id = person AND n.kind = what AND n.read_at IS NULL AND n.created_at > now() - interval '1 day'
            AND (what <> 'new_request' OR n.instance_id = instance)
        ORDER BY n.created_at DESC LIMIT 1), gen_random_uuid()))
$$;

-- Kto obsługuje serwer: jego administratorzy i główni administratorzy.
CREATE FUNCTION user_data.server_admins(instance uuid) RETURNS SETOF uuid
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT u.user_id FROM identity.users u WHERE u.blocked_at IS NULL
        AND (u.is_main_admin OR EXISTS (SELECT FROM identity.instance_admins a WHERE a.user_id = u.user_id AND a.instance_id = instance))
$$;

CREATE FUNCTION user_data.server_name(instance uuid) RETURNS text
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$ SELECT name FROM availability.instances WHERE instance_id = instance $$;

-- Zmiana stanu prośby. Osoby bez dostępu do serwera nic nie dostają.
CREATE FUNCTION user_data.request_changed() RETURNS trigger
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
            WHERE t.asked_id = NEW.asked_id AND c.removed_at IS NULL AND c.type <> 'series' AND i.is_initialized AND c.first_seen_at > coalesce(i.initialized_at, '-infinity')));
    RETURN NULL;
END
$$;
CREATE TRIGGER request_changed AFTER UPDATE OF state ON user_data.requests
    FOR EACH ROW WHEN (OLD.state <> NEW.state AND NEW.state <> 'new') EXECUTE FUNCTION user_data.request_changed();

CREATE FUNCTION user_data.request_added() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM user_data.notify(person, 'new_request', NEW.instance_id, NEW.request_id, NULL, NULL) FROM user_data.server_admins(NEW.instance_id) person;
    RETURN NULL;
END
$$;
CREATE TRIGGER request_added AFTER INSERT ON user_data.requests FOR EACH ROW EXECUTE FUNCTION user_data.request_added();

CREATE FUNCTION user_data.linked_by_server() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM user_data.notify(NEW.user_id, 'linked', NEW.instance_id, NULL, NULL, NULL);
    RETURN NULL;
END
$$;
CREATE TRIGGER linked_by_server AFTER INSERT ON user_data.links FOR EACH ROW WHEN (NEW.by_server AND NEW.user_id IS NOT NULL) EXECUTE FUNCTION user_data.linked_by_server();

-- Kiedy portal powiedział o tytule, że już jest. NULL: jeszcze czekamy.
ALTER TABLE user_data.watchlist ADD COLUMN noticed_at timestamptz;
UPDATE user_data.watchlist w SET noticed_at = now()
WHERE EXISTS (SELECT FROM availability.visible_copies(w.user_id) v WHERE v.media_id = w.media_id);
CREATE INDEX watchlist_waiting ON user_data.watchlist (media_id) WHERE noticed_at IS NULL;

-- Szuka tego, co się wydarzyło przy importach: spełnionych próśb, tytułów z listy „Chcę obejrzeć” i nowej pracy dla moderatorów.
-- Woła ją API co pół minuty. Druga replika w tym czasie nic nie robi.
CREATE FUNCTION user_data.collect_events() RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
BEGIN
    IF NOT pg_try_advisory_xact_lock(7311592041) THEN RETURN false; END IF;

    UPDATE user_data.requests r SET state = 'done', changed_at = now()
    FROM catalog.asked t, availability.instances i
    WHERE r.state IN ('new', 'accepted') AND t.asked_id = r.asked_id AND t.type = r.type AND i.instance_id = r.instance_id AND i.is_active
        AND EXISTS (SELECT FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
            WHERE c.instance_id = r.instance_id AND c.media_id = t.media_id AND c.removed_at IS NULL AND c.type <> 'series')
        AND NOT EXISTS (SELECT FROM unnest(r.seasons) s(number) WHERE NOT availability.season_here(r.instance_id, t.media_id, s.number,
            (SELECT (x->>'aired')::integer FROM jsonb_array_elements(t.seasons) x WHERE (x->>'number')::integer = s.number)));

    WITH here AS (
        SELECT w.user_id, w.media_id, min(greatest(c.first_seen_at, a.created_at)) AS since,
            min(greatest(c.first_seen_at, a.created_at)) FILTER (WHERE i.is_initialized AND greatest(c.first_seen_at, a.created_at) > coalesce(i.initialized_at, '-infinity')) AS news
        FROM user_data.watchlist w
        JOIN availability.user_assignments a USING (user_id)
        JOIN availability.instances i ON i.instance_id = a.instance_id AND i.is_active AND i.access_mode = 'assigned'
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
    INSERT INTO user_data.notices (user_id, kind, media_id, batch) SELECT user_id, 'watchlist', media_id, batch FROM noticed JOIN batches USING (user_id) WHERE is_news;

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

-- Serwery, które się nie odzywają. O każdej przerwie mówimy raz. Gdy serwer wrócił, czekający mail nie ma już sensu.
CREATE FUNCTION user_data.collect_silent(servers uuid[], contacts timestamptz[]) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(7311592042);
    UPDATE user_data.notices SET mail_waits = false WHERE mail_waits AND kind = 'server_silent' AND instance_id <> ALL (servers);
    PERFORM user_data.notify(person, 'server_silent', s.instance_id, NULL, NULL, s.contact)
    FROM unnest(servers, contacts) s(instance_id, contact) JOIN availability.instances i ON i.instance_id = s.instance_id AND i.is_active
    CROSS JOIN LATERAL user_data.server_admins(s.instance_id) person
    WHERE NOT EXISTS (SELECT FROM user_data.notices n WHERE n.user_id = person AND n.kind = 'server_silent' AND n.instance_id = s.instance_id AND n.happened_at >= s.contact);
END
$$;

CREATE FUNCTION user_data.collect_backup_failure() RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    SELECT user_data.notify(user_id, 'backup_failed', NULL, NULL, NULL, NULL) FROM identity.users WHERE is_main_admin AND blocked_at IS NULL
$$;

-- Powiadomienia, które ta osoba może zobaczyć w tej chwili. Dostęp do serwera, tytułu i rolę sprawdzamy przy każdym odczycie.
CREATE FUNCTION user_data.notice_rows(person uuid) RETURNS TABLE (
    notice_id uuid, batch uuid, kind text, created_at timestamptz, read_at timestamptz, mail_id uuid, happened_at timestamptz, instance_id uuid, server text,
    request_id uuid, media_id uuid, title_pl text, title_en text, year integer, imdb_id text, tmdb_id integer, seasons integer[], reason text, amount integer)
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
        CASE WHEN n.kind = 'moderation' THEN (SELECT p.amount FROM pending p) END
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
        WHEN n.kind = 'watchlist' THEN w.title_en IS NOT NULL AND EXISTS (SELECT FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
            WHERE c.media_id = n.media_id AND c.removed_at IS NULL AND c.type <> 'series' AND c.instance_id IN (SELECT instance_id FROM mine))
        WHEN n.kind = 'linked' THEN n.instance_id IN (SELECT instance_id FROM mine)
        WHEN n.kind IN ('new_request', 'server_silent') THEN me.is_main_admin OR n.instance_id = ANY (me.managed)
        WHEN n.kind = 'moderation' THEN (SELECT p.amount FROM pending p) > 0
        WHEN n.kind = 'backup_failed' THEN me.is_main_admin
        ELSE false END
$$;

-- Jedyne, co worker wie o powiadomieniach: treść maila, który właśnie wysyła, bez danych odbiorcy.
-- Pusto, gdy adres już do nikogo nie należy, osoba jest zablokowana, wyłączyła maile albo straciła dostęp.
CREATE FUNCTION availability.mail_notices(mail uuid, recipient text) RETURNS TABLE (
    kind text, server text, title_pl text, title_en text, year integer, imdb_id text, tmdb_id integer, seasons integer[], reason text, amount integer, happened_at timestamptz)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT n.kind, n.server, n.title_pl, n.title_en, n.year, n.imdb_id, n.tmdb_id, n.seasons, n.reason, n.amount, n.happened_at
    FROM user_data.notice_mails m
    JOIN identity.users u ON u.user_id = m.user_id AND u.email = recipient AND u.blocked_at IS NULL AND u.email_verified_at IS NOT NULL
    LEFT JOIN user_data.mail_preferences p ON p.user_id = m.user_id
    CROSS JOIN LATERAL user_data.notice_rows(m.user_id) n
    WHERE m.mail_id = mail AND n.mail_id = mail AND p.stopped_at IS NULL AND user_data.topic(n.kind) = ANY (coalesce(p.topics, '{requests}'))
    ORDER BY n.created_at, n.notice_id
$$;
GRANT EXECUTE ON FUNCTION availability.mail_notices(uuid, text) TO filmodex_availability;

-- Utrata serwera kończy też prośby na nim. Ta sama droga obsługuje odebranie dostępu, cofnięcie serwera i usunięcie konta.
CREATE OR REPLACE FUNCTION availability.end_links(instance uuid, person uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE user_data.links SET ended_at = now(), code_hash = NULL
    WHERE instance_id = instance AND ended_at IS NULL AND (person IS NULL OR user_id = person);
    DELETE FROM user_data.account_refs WHERE instance_id = instance AND (person IS NULL OR user_id = person);
    DELETE FROM user_data.request_people p USING user_data.requests r
    WHERE r.request_id = p.request_id AND r.instance_id = instance AND (person IS NULL OR p.user_id = person);
$$;

-- Porządki: zakończone prośby po pół roku, powiadomienia po trzech miesiącach, tytuły bez próśb po dniu.
-- Dane do otwartych próśb odświeżamy przed upływem 180 dni, a seriale co tydzień, bo dochodzą im odcinki.
CREATE FUNCTION user_data.tidy_requests() RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    DELETE FROM user_data.requests WHERE state IN ('rejected', 'done') AND changed_at <= now() - interval '180 days';
    DELETE FROM user_data.notices WHERE created_at <= now() - interval '90 days';
    DELETE FROM user_data.notice_mails WHERE created_at <= now() - interval '90 days';
    DELETE FROM catalog.asked_titles a WHERE used_at <= now() - interval '1 day'
        AND NOT EXISTS (SELECT FROM user_data.requests r WHERE r.asked_id = a.asked_id)
        AND NOT EXISTS (SELECT FROM catalog.asked_titles o WHERE o.same_as = a.asked_id);
    UPDATE catalog.asked_titles a SET poster = NULL, poster_at = NULL WHERE poster_at <= now() - interval '180 days';
    UPDATE catalog.asked_titles a SET wanted_at = now(), attempts = 0, next_try_at = now()
    WHERE wanted_at IS NULL AND next_try_at <= now() AND (SELECT enabled AND NOT paused FROM catalog.vod_settings)
        AND EXISTS (SELECT FROM user_data.requests r JOIN catalog.asked_titles o ON o.asked_id = r.asked_id
            WHERE coalesce(o.same_as, o.asked_id) = a.asked_id AND r.state IN ('new', 'accepted')
                AND (a.checked_at IS NULL OR a.checked_at <= now() - CASE WHEN r.seasons <> '{}' THEN interval '7 days' ELSE interval '150 days' END));
$$;

GRANT EXECUTE ON FUNCTION user_data.collect_events(), user_data.collect_silent(uuid[], timestamptz[]), user_data.collect_backup_failure(),
    user_data.notice_rows(uuid), user_data.tidy_requests(), user_data.topic(text), user_data.server_name(uuid) TO filmodex_user_data;
