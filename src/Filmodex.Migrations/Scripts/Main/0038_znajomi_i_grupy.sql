-- Znajomi, grupy i wspólny wybór tytułu. Domyślnie nikt nikogo nie widzi, a zgoda na użycie historii jest osobno w każdej grupie.

-- Zaznaczenia z podpowiedzi zostawały po usuniętych kontach.
DELETE FROM user_data.taste t WHERE NOT EXISTS (SELECT FROM identity.users u WHERE u.user_id = t.user_id);

-- OSOBY

-- findable: inni mogą znaleźć tę osobę po nazwie.
ALTER TABLE user_data.preferences ADD COLUMN findable boolean NOT NULL DEFAULT false;
ALTER TABLE user_data.preferences DROP CONSTRAINT preferences_history_visibility_check,
    ADD CONSTRAINT preferences_history_visibility_check CHECK (history_visibility IN ('me', 'friends', 'everyone'));

-- Znajomość to dwa wiersze, po jednym dla każdej strony. history_at: user_id pozwala friend_id użyć swojej historii przy wspólnym wyborze.
CREATE TABLE user_data.friends (
    user_id    uuid NOT NULL,
    friend_id  uuid NOT NULL,
    since      timestamptz NOT NULL DEFAULT now(),
    history_at timestamptz,
    PRIMARY KEY (user_id, friend_id),
    CHECK (user_id <> friend_id)
);
CREATE INDEX friends_other ON user_data.friends (friend_id);

-- Odmowa zostaje w bazie do końca ważności zaproszenia, żeby nadawca nic nie zauważył i nie mógł zaprosić od razu jeszcze raz.
CREATE TABLE user_data.friend_invitations (
    from_id    uuid NOT NULL,
    to_id      uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    refused_at timestamptz,
    withdrawn  boolean NOT NULL DEFAULT false,
    PRIMARY KEY (from_id, to_id),
    CHECK (from_id <> to_id)
);
CREATE INDEX friend_invitations_to ON user_data.friend_invitations (to_id);

-- Jednorazowe kody. Zostaje tylko skrót.
CREATE TABLE user_data.friend_codes (
    code_hash  bytea PRIMARY KEY,
    user_id    uuid NOT NULL,
    expires_at timestamptz NOT NULL
);
CREATE INDEX friend_codes_user ON user_data.friend_codes (user_id);

CREATE TABLE user_data.person_blocks (
    user_id    uuid NOT NULL,
    blocked_id uuid NOT NULL,
    at         timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, blocked_id),
    CHECK (user_id <> blocked_id)
);
CREATE INDEX person_blocks_other ON user_data.person_blocks (blocked_id);

CREATE FUNCTION user_data.apart(one uuid, other uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path = ''
AS $$ SELECT EXISTS (SELECT FROM user_data.person_blocks b WHERE b.user_id = one AND b.blocked_id = other OR b.user_id = other AND b.blocked_id = one) $$;

-- GRUPY

CREATE TABLE user_data.groups (
    group_id   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name       text NOT NULL CHECK (length(name) BETWEEN 1 AND 60),
    created_at timestamptz NOT NULL DEFAULT now()
);

-- history_at: zgoda na użycie historii przy wspólnym wyborze. Obejmuje tylko osoby, które były w grupie w chwili zgody.
CREATE TABLE user_data.group_members (
    group_id   uuid NOT NULL REFERENCES user_data.groups ON DELETE CASCADE,
    user_id    uuid NOT NULL,
    joined_at  timestamptz NOT NULL DEFAULT clock_timestamp(),
    is_owner   boolean NOT NULL DEFAULT false,
    history_at timestamptz,
    PRIMARY KEY (group_id, user_id)
);
CREATE UNIQUE INDEX group_members_owner ON user_data.group_members (group_id) WHERE is_owner;
CREATE INDEX group_members_user ON user_data.group_members (user_id);

CREATE TABLE user_data.group_invitations (
    group_id   uuid NOT NULL REFERENCES user_data.groups ON DELETE CASCADE,
    user_id    uuid NOT NULL,
    from_id    uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    refused_at timestamptz,
    withdrawn  boolean NOT NULL DEFAULT false,
    PRIMARY KEY (group_id, user_id)
);
CREATE INDEX group_invitations_user ON user_data.group_invitations (user_id);

-- Znajomi i osoby ze wspólnych grup, bez zablokowanych w którąkolwiek stronę.
CREATE FUNCTION user_data.circle(viewer uuid) RETURNS SETOF uuid
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT p.id FROM (
        SELECT f.friend_id AS id FROM user_data.friends f WHERE f.user_id = viewer
        UNION
        SELECT o.user_id FROM user_data.group_members m JOIN user_data.group_members o ON o.group_id = m.group_id AND o.user_id <> viewer WHERE m.user_id = viewer
    ) p WHERE NOT user_data.apart(viewer, p.id)
$$;

-- GŁOSOWANIA

-- Po zakończeniu zostają tylko sumy przy tytułach. Kto jak głosował, znika razem z vote_people.
CREATE TABLE user_data.votes (
    vote_id    uuid PRIMARY KEY DEFAULT uuidv7(),
    group_id   uuid NOT NULL REFERENCES user_data.groups ON DELETE CASCADE,
    started_by uuid,
    created_at timestamptz NOT NULL DEFAULT now(),
    ends_at    timestamptz NOT NULL,
    ended_at   timestamptz,
    winner     uuid,
    voters     integer
);
CREATE UNIQUE INDEX votes_running ON user_data.votes (group_id) WHERE ended_at IS NULL;
CREATE INDEX votes_group ON user_data.votes (group_id, created_at DESC);

CREATE TABLE user_data.vote_titles (
    vote_id  uuid NOT NULL REFERENCES user_data.votes ON DELETE CASCADE,
    media_id uuid NOT NULL,
    place    integer NOT NULL,
    yes      integer,
    maybe    integer,
    no       integer,
    PRIMARY KEY (vote_id, media_id)
);
CREATE INDEX vote_titles_media ON user_data.vote_titles (media_id);

CREATE TABLE user_data.vote_people (
    vote_id uuid NOT NULL REFERENCES user_data.votes ON DELETE CASCADE,
    user_id uuid NOT NULL,
    done_at timestamptz,
    PRIMARY KEY (vote_id, user_id)
);
CREATE INDEX vote_people_user ON user_data.vote_people (user_id);

CREATE TABLE user_data.ballots (
    vote_id  uuid NOT NULL,
    user_id  uuid NOT NULL,
    media_id uuid NOT NULL,
    choice   text NOT NULL CHECK (choice IN ('yes', 'maybe', 'no')),
    PRIMARY KEY (vote_id, user_id, media_id),
    FOREIGN KEY (vote_id, user_id) REFERENCES user_data.vote_people ON DELETE CASCADE,
    FOREIGN KEY (vote_id, media_id) REFERENCES user_data.vote_titles ON DELETE CASCADE ON UPDATE CASCADE
);
CREATE INDEX ballots_title ON user_data.ballots (vote_id, media_id);

-- POWIADOMIENIA

ALTER TABLE user_data.notices ADD COLUMN from_id uuid, ADD COLUMN group_id uuid REFERENCES user_data.groups ON DELETE CASCADE,
    ADD COLUMN vote_id uuid REFERENCES user_data.votes ON DELETE CASCADE,
    DROP CONSTRAINT notices_kind_check, ADD CONSTRAINT notices_kind_check CHECK (kind IN ('request_accepted', 'request_rejected', 'request_done', 'watchlist', 'linked',
        'new_request', 'moderation', 'server_silent', 'backup_failed', 'friend_invited', 'group_invited', 'vote_started', 'vote_ended'));
CREATE INDEX notices_group ON user_data.notices (group_id) WHERE group_id IS NOT NULL;
CREATE INDEX notices_vote ON user_data.notices (vote_id) WHERE vote_id IS NOT NULL;
ALTER TABLE user_data.mail_preferences DROP CONSTRAINT mail_preferences_topics_check,
    ADD CONSTRAINT mail_preferences_topics_check CHECK (topics <@ '{requests,watchlist,linked,groups,new_requests,moderation,servers,backups}');

CREATE OR REPLACE FUNCTION user_data.topic(kind text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE WHEN kind LIKE 'request\_%' THEN 'requests' WHEN kind = 'new_request' THEN 'new_requests' WHEN kind = 'server_silent' THEN 'servers'
    WHEN kind = 'backup_failed' THEN 'backups' WHEN kind IN ('friend_invited', 'group_invited', 'vote_started', 'vote_ended') THEN 'groups' ELSE kind END;

CREATE FUNCTION user_data.notify_circle(person uuid, what text, sender uuid, grp uuid, vote uuid, title uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    INSERT INTO user_data.notices (user_id, kind, from_id, group_id, vote_id, media_id, batch)
    VALUES (person, what, sender, grp, vote, title, coalesce((
        SELECT n.batch FROM user_data.notices n WHERE n.user_id = person AND n.kind = what AND n.read_at IS NULL AND n.created_at > now() - interval '1 day'
        ORDER BY n.created_at DESC LIMIT 1), gen_random_uuid()))
$$;

CREATE OR REPLACE FUNCTION user_data.notice_rows(person uuid) RETURNS TABLE (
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
        -- Zaproszenie znika, gdy ktoś na nie odpowie, cofnie je albo zablokuje drugą osobę.
        WHEN n.kind = 'friend_invited' THEN EXISTS (SELECT FROM user_data.friend_invitations f JOIN identity.users u ON u.user_id = f.from_id AND u.blocked_at IS NULL
            WHERE f.from_id = n.from_id AND f.to_id = person AND f.refused_at IS NULL AND NOT f.withdrawn AND f.created_at > now() - interval '30 days')
        WHEN n.kind = 'group_invited' THEN EXISTS (SELECT FROM user_data.group_invitations g
            WHERE g.group_id = n.group_id AND g.user_id = person AND g.refused_at IS NULL AND NOT g.withdrawn AND g.created_at > now() - interval '30 days')
        WHEN n.kind = 'vote_started' THEN EXISTS (SELECT FROM user_data.vote_people p WHERE p.vote_id = n.vote_id AND p.user_id = person)
        WHEN n.kind = 'vote_ended' THEN EXISTS (SELECT FROM user_data.group_members g WHERE g.group_id = n.group_id AND g.user_id = person)
        ELSE false END
$$;

-- PRZEBIEG GŁOSOWANIA. Każda zmiana grupy i głosowania najpierw blokuje wiersz grupy, więc nic się tu nie rozminie.

-- Głosują tylko obecni członkowie, których konta nie są zablokowane.
CREATE FUNCTION user_data.voters(vote uuid) RETURNS TABLE (user_id uuid, done boolean)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT p.user_id, p.done_at IS NOT NULL FROM user_data.vote_people p JOIN user_data.votes v USING (vote_id)
    JOIN user_data.group_members m ON m.group_id = v.group_id AND m.user_id = p.user_id
    JOIN identity.users u ON u.user_id = p.user_id AND u.blocked_at IS NULL WHERE p.vote_id = vote
$$;

-- Tak: 2, może: 1, nie: -2. Przy remisie mniej „nie”, potem więcej „tak”, a na końcu miejsce na liście.
CREATE FUNCTION user_data.end_vote(ending uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    grp uuid := (SELECT v.group_id FROM user_data.votes v WHERE v.vote_id = ending);
    best uuid;
BEGIN
    PERFORM FROM user_data.groups g WHERE g.group_id = grp FOR UPDATE;
    PERFORM FROM user_data.votes v WHERE v.vote_id = ending AND v.ended_at IS NULL FOR UPDATE;
    IF NOT FOUND THEN RETURN; END IF;
    UPDATE user_data.vote_titles t SET yes = s.yes, maybe = s.maybe, no = s.no FROM (
        SELECT o.media_id, count(*) FILTER (WHERE b.choice = 'yes') AS yes, count(*) FILTER (WHERE b.choice = 'maybe') AS maybe, count(*) FILTER (WHERE b.choice = 'no') AS no
        FROM user_data.vote_titles o LEFT JOIN user_data.ballots b ON b.vote_id = o.vote_id AND b.media_id = o.media_id AND b.user_id IN (SELECT w.user_id FROM user_data.voters(ending) w)
        WHERE o.vote_id = ending GROUP BY o.media_id
    ) s WHERE t.vote_id = ending AND t.media_id = s.media_id;
    best := (SELECT t.media_id FROM user_data.vote_titles t JOIN catalog.media m ON m.media_id = t.media_id AND m.hidden_at IS NULL
        WHERE t.vote_id = ending AND 2 * t.yes + t.maybe - 2 * t.no > 0 ORDER BY 2 * t.yes + t.maybe - 2 * t.no DESC, t.no, t.yes DESC, t.place LIMIT 1);
    UPDATE user_data.votes v SET ended_at = now(), winner = best, voters = (
        SELECT count(DISTINCT b.user_id) FROM user_data.ballots b WHERE b.vote_id = ending AND b.user_id IN (SELECT w.user_id FROM user_data.voters(ending) w)) WHERE v.vote_id = ending;
    PERFORM user_data.notify_circle(w.user_id, 'vote_ended', NULL, grp, ending, best) FROM user_data.voters(ending) w;
    DELETE FROM user_data.vote_people p WHERE p.vote_id = ending;
END
$$;

-- Kończy głosowanie, gdy wszyscy, którzy mają głosować, skończyli.
CREATE FUNCTION user_data.finish_vote(grp uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    running uuid;
BEGIN
    PERFORM FROM user_data.groups g WHERE g.group_id = grp FOR UPDATE;
    running := (SELECT v.vote_id FROM user_data.votes v WHERE v.group_id = grp AND v.ended_at IS NULL);
    IF running IS NOT NULL AND NOT EXISTS (SELECT FROM user_data.voters(running) w WHERE NOT w.done) THEN PERFORM user_data.end_vote(running); END IF;
END
$$;

-- Nowym właścicielem zostaje osoba, która jest w grupie najdłużej.
CREATE FUNCTION user_data.pass_group(grp uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    heir uuid := (SELECT m.user_id FROM user_data.group_members m JOIN identity.users u ON u.user_id = m.user_id AND u.blocked_at IS NULL
        WHERE m.group_id = grp ORDER BY m.joined_at, m.user_id LIMIT 1);
BEGIN
    IF heir IS NULL THEN RETURN; END IF;
    UPDATE user_data.group_members m SET is_owner = false WHERE m.group_id = grp AND m.is_owner;
    UPDATE user_data.group_members m SET is_owner = true WHERE m.group_id = grp AND m.user_id = heir;
END
$$;

-- Wyjście z grupy, także usunięcie przez właściciela. Głosy tej osoby znikają od razu. Ostatni zamyka grupę.
CREATE FUNCTION user_data.leave_group(grp uuid, person uuid) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    owned boolean;
BEGIN
    PERFORM FROM user_data.groups g WHERE g.group_id = grp FOR UPDATE;
    DELETE FROM user_data.group_members m WHERE m.group_id = grp AND m.user_id = person RETURNING m.is_owner INTO owned;
    IF owned IS NULL THEN RETURN false; END IF;
    DELETE FROM user_data.vote_people p USING user_data.votes v WHERE v.vote_id = p.vote_id AND v.group_id = grp AND p.user_id = person;
    IF NOT EXISTS (SELECT FROM user_data.group_members m WHERE m.group_id = grp) THEN
        DELETE FROM user_data.groups g WHERE g.group_id = grp;
        RETURN true;
    END IF;
    IF owned THEN PERFORM user_data.pass_group(grp); END IF;
    PERFORM user_data.finish_vote(grp);
    RETURN true;
END
$$;

-- Usunięcie konta: wyjście ze wszystkich grup i ślady w obie strony.
CREATE FUNCTION user_data.forget_circle(person uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM user_data.leave_group(m.group_id, person) FROM (SELECT o.group_id FROM user_data.group_members o WHERE o.user_id = person ORDER BY o.group_id) m;
    DELETE FROM user_data.friends f WHERE person IN (f.user_id, f.friend_id);
    DELETE FROM user_data.friend_invitations f WHERE person IN (f.from_id, f.to_id);
    DELETE FROM user_data.friend_codes f WHERE f.user_id = person;
    DELETE FROM user_data.person_blocks b WHERE person IN (b.user_id, b.blocked_id);
    DELETE FROM user_data.group_invitations g WHERE g.user_id = person;
    DELETE FROM user_data.notices n WHERE n.from_id = person;
    UPDATE user_data.votes v SET started_by = NULL WHERE v.started_by = person;
END
$$;

-- Zablokowane konto znika innym z oczu, bo nikt nie dostaje jego nazwy. Grupa nie może jednak zostać bez właściciela, a głosowanie na nie czekać.
CREATE FUNCTION user_data.person_stopped() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM g.group_id FROM user_data.groups g JOIN user_data.group_members m USING (group_id) WHERE m.user_id = NEW.user_id ORDER BY g.group_id FOR UPDATE OF g;
    PERFORM user_data.pass_group(m.group_id) FROM user_data.group_members m WHERE m.user_id = NEW.user_id AND m.is_owner;
    PERFORM user_data.finish_vote(m.group_id) FROM user_data.group_members m WHERE m.user_id = NEW.user_id;
    RETURN NULL;
END
$$;
CREATE TRIGGER person_stopped AFTER UPDATE OF blocked_at ON identity.users
    FOR EACH ROW WHEN (OLD.blocked_at IS NULL AND NEW.blocked_at IS NOT NULL) EXECUTE FUNCTION user_data.person_stopped();

-- Co pół minuty: głosowania, którym minął czas.
CREATE FUNCTION user_data.end_due_votes() RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$ SELECT user_data.end_vote(v.vote_id) FROM (SELECT vote_id FROM user_data.votes WHERE ended_at IS NULL AND ends_at <= now() ORDER BY group_id) v $$;

CREATE FUNCTION user_data.tidy_circles() RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    DELETE FROM user_data.friend_codes WHERE expires_at <= now();
    DELETE FROM user_data.friend_invitations WHERE created_at <= now() - interval '30 days';
    DELETE FROM user_data.group_invitations WHERE created_at <= now() - interval '30 days';
    DELETE FROM user_data.votes WHERE ended_at <= now() - interval '30 days';
$$;

GRANT EXECUTE ON FUNCTION user_data.apart(uuid, uuid), user_data.circle(uuid), user_data.notify_circle(uuid, text, uuid, uuid, uuid, uuid), user_data.voters(uuid), user_data.end_vote(uuid),
    user_data.finish_vote(uuid), user_data.leave_group(uuid, uuid), user_data.forget_circle(uuid), user_data.end_due_votes(), user_data.tidy_circles() TO filmodex_user_data;

-- Trzy funkcje bez zmian poza głosowaniami: usunięcie, połączenie i porządki tytułów spoza serwerów.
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
        AND NOT EXISTS (SELECT FROM catalog.history h WHERE h.media_id = m.media_id);
END
$$;
