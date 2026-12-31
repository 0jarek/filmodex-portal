-- POWIĄZANIA KONT, HISTORIA, ULUBIONE I OCENY
-- Wszystko jest w user_data, bo to dane prywatne. Inne role dostają tylko to, co wymieniono na końcu.

-- Tytuł składa się z części: film ma jedną, pustą, a serial po jednej na odcinek. „1x5” to numer, „@20240501” data, a „#...” sam plik.
CREATE FUNCTION availability.day_part(day date) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN '@' || (extract(year FROM day)::int * 10000 + extract(month FROM day)::int * 100 + extract(day FROM day)::int)::text;

-- Plik z kilkoma odcinkami to kilka części. Osobno, bo zapytanie w środku copy_parts nie pozwala bazie jej wkleić, a wtedy jest 20 razy wolniejsza.
-- Z tego samego powodu liczby są jawnie zamienione na tekst.
CREATE FUNCTION availability.several_parts(season integer, first integer, last integer) RETURNS text[]
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN ARRAY(SELECT coalesce(season::text, '') || 'x' || n::text FROM generate_series(first, last) n);

CREATE FUNCTION availability.copy_parts(type text, season integer, number integer, number_end integer, air_date date, copy_id text) RETURNS text[]
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE
    WHEN type = 'movie' THEN ARRAY['']
    WHEN type <> 'episode' THEN NULL
    -- Granica 100 odcinków chroni przed błędnym numerem końca.
    WHEN number_end > number THEN availability.several_parts(season, number, least(number_end, number + 99))
    WHEN number IS NOT NULL THEN ARRAY[coalesce(season::text, '') || 'x' || number::text]
    WHEN air_date IS NOT NULL THEN ARRAY[availability.day_part(air_date)]
    ELSE ARRAY['#' || md5(copy_id)] END;
GRANT EXECUTE ON FUNCTION availability.copy_parts(text, integer, integer, integer, date, text), availability.several_parts(integer, integer, integer), availability.day_part(date) TO filmodex_search;

-- POWIĄZANIA

-- Bez user_id to kod, który czeka. Zakończone powiązanie zostaje, dopóki jest po nim historia.
CREATE TABLE user_data.links (
    link_id            uuid PRIMARY KEY,
    instance_id        uuid NOT NULL,
    user_id            uuid,
    code_hash          bytea UNIQUE,
    expires_at         timestamptz,
    created_at         timestamptz NOT NULL DEFAULT now(),
    linked_at          timestamptz,
    -- Połączył administrator Jellyfina, więc osoba ma o tym zobaczyć powiadomienie.
    by_server          boolean NOT NULL DEFAULT false,
    notice_seen_at     timestamptz,
    ended_at           timestamptz,
    history_revision   bigint NOT NULL DEFAULT 0,
    favorites_revision bigint NOT NULL DEFAULT 0,
    -- „Usuń całą moją historię”: starszego stanu z tego serwera już nie przyjmujemy.
    cleared_at         timestamptz
);
-- Na jednym serwerze jedno konto portalu ma jedno konto Jellyfina.
CREATE UNIQUE INDEX links_active ON user_data.links (instance_id, user_id) WHERE ended_at IS NULL AND user_id IS NOT NULL;
CREATE INDEX links_user ON user_data.links (user_id);

-- Losowy numer konta, osobny dla każdego serwera, żeby dwa serwery nie rozpoznały po nim tej samej osoby.
CREATE TABLE user_data.account_refs (
    account_ref uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    instance_id uuid NOT NULL,
    user_id     uuid NOT NULL,
    UNIQUE (instance_id, user_id)
);

-- HISTORIA

-- Stan jednej kopii z jednego powiązania. media_id i parts zostają także po usunięciu pliku.
CREATE TABLE user_data.watch_states (
    link_id     uuid NOT NULL,
    copy_id     text NOT NULL,
    user_id     uuid NOT NULL,
    instance_id uuid NOT NULL,
    revision    bigint NOT NULL,
    -- NULL: plik czeka na dopasowanie.
    media_id    uuid,
    parts       text[],
    -- Poziom serwera: ostatni stan. NULL: serwer nic o tym nie powiedział.
    watched     boolean,
    date_kind   text CHECK (date_kind IN ('played', 'marked', 'unknown')),
    -- Poziom portalu: kiedyś obejrzane. Tego serwer już nie cofa.
    seen        boolean NOT NULL DEFAULT false,
    seen_at     timestamptz,
    played_at   timestamptz,
    -- Kiedy serwer zmienił „nieobejrzane” na „obejrzane” bez nowej daty.
    turned_at   timestamptz,
    progress    smallint CHECK (progress BETWEEN 1 AND 99),
    progress_at timestamptz,
    PRIMARY KEY (link_id, copy_id)
);
CREATE INDEX watch_states_user ON user_data.watch_states (user_id, media_id);
CREATE INDEX watch_states_media ON user_data.watch_states (media_id) WHERE seen;
CREATE INDEX watch_states_copy ON user_data.watch_states (instance_id, copy_id);
CREATE INDEX watch_states_progress ON user_data.watch_states (user_id) WHERE progress IS NOT NULL;

-- To, co ktoś sam ustawił w portalu. false to „nie oglądałem”: przebija wszystko, co było wiadomo do chwili at.
CREATE TABLE user_data.watch_marks (
    user_id  uuid NOT NULL,
    media_id uuid NOT NULL,
    part     text NOT NULL,
    watched  boolean NOT NULL,
    at       timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, media_id, part)
);
CREATE INDEX watch_marks_media ON user_data.watch_marks (media_id) WHERE watched;

-- Jedyne miejsce, które mówi, co jest obejrzane w portalu. played_at to jedyna data do pokazania.
CREATE VIEW user_data.watched AS
SELECT user_id, media_id, part, max(played_at) AS played_at, max(seen_at) AS seen_at
FROM (
    SELECT w.user_id, w.media_id, p.part, CASE WHEN m.watched IS NOT FALSE OR w.played_at > m.at THEN w.played_at END AS played_at, w.seen_at
    FROM user_data.watch_states w
    CROSS JOIN LATERAL unnest(w.parts) p(part)
    LEFT JOIN user_data.watch_marks m ON m.user_id = w.user_id AND m.media_id = w.media_id AND m.part = p.part
    WHERE w.seen AND w.media_id IS NOT NULL AND (m.watched IS NOT FALSE OR w.seen_at > m.at OR w.turned_at > m.at)
    UNION ALL
    SELECT user_id, media_id, part, NULL, at FROM user_data.watch_marks WHERE watched
) s GROUP BY user_id, media_id, part;

-- Zaczęte i nieskończone. Późniejsze obejrzenie, także na innym serwerze, i oznaczenie w portalu kończą sprawę.
CREATE VIEW user_data.in_progress AS
SELECT w.user_id, w.media_id, p.part, w.instance_id, w.progress, w.progress_at
FROM user_data.watch_states w
CROSS JOIN LATERAL unnest(w.parts) p(part)
WHERE w.progress IS NOT NULL AND w.media_id IS NOT NULL
    AND NOT EXISTS (SELECT FROM user_data.watch_marks m WHERE m.user_id = w.user_id AND m.media_id = w.media_id AND m.part = p.part
        AND (w.progress_at > m.at) IS NOT TRUE)
    AND NOT EXISTS (SELECT FROM user_data.watch_states o WHERE o.user_id = w.user_id AND o.media_id = w.media_id AND p.part = ANY (o.parts)
        AND o.seen AND o.seen_at > w.progress_at);

-- Kto widzi historię. „friends” dojdzie, gdy portal będzie miał znajomych.
CREATE TABLE user_data.preferences (
    user_id            uuid PRIMARY KEY,
    history_visibility text NOT NULL DEFAULT 'me' CHECK (history_visibility IN ('me', 'everyone'))
);

-- ULUBIONE

CREATE TABLE user_data.favorite_states (
    link_id     uuid NOT NULL REFERENCES user_data.links ON DELETE CASCADE,
    copy_id     text NOT NULL,
    instance_id uuid NOT NULL,
    revision    bigint NOT NULL,
    media_id    uuid,
    favorite    boolean NOT NULL,
    PRIMARY KEY (link_id, copy_id)
);
CREATE INDEX favorite_states_copy ON user_data.favorite_states (instance_id, copy_id);

-- Tytuł dodany z portalu. Plugin oznacza jedną kopię i sam o niej napisze, więc wiersz znika przy pierwszej wiadomości o tym tytule.
CREATE TABLE user_data.favorite_added (
    link_id  uuid NOT NULL REFERENCES user_data.links ON DELETE CASCADE,
    media_id uuid NOT NULL,
    PRIMARY KEY (link_id, media_id)
);

CREATE VIEW user_data.favorites AS
SELECT l.user_id, l.instance_id, f.media_id FROM user_data.links l
JOIN (SELECT link_id, media_id FROM user_data.favorite_states WHERE favorite AND media_id IS NOT NULL
      UNION SELECT link_id, media_id FROM user_data.favorite_added) f USING (link_id)
WHERE l.ended_at IS NULL;

-- Najwyżej jedna prośba o tytuł na powiązanie. Nowa zastępuje poprzednią.
CREATE TABLE user_data.favorite_requests (
    request_id  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    link_id     uuid NOT NULL REFERENCES user_data.links ON DELETE CASCADE,
    media_id    uuid NOT NULL,
    favorite    boolean NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    sent_at     timestamptz,
    -- NULL: czeka. expired: serwer nie odebrał jej przez dobę.
    result      text CHECK (result IN ('done', 'superseded', 'not_available', 'failed', 'expired')),
    finished_at timestamptz,
    UNIQUE (link_id, media_id)
);
CREATE INDEX favorite_requests_waiting ON user_data.favorite_requests (link_id) WHERE result IS NULL;

-- Po rozłączeniu nie wiadomo, co jest ulubione, więc tego nie trzymamy. Historia zostaje.
CREATE FUNCTION user_data.link_ended() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    DELETE FROM user_data.favorite_states WHERE link_id = NEW.link_id;
    DELETE FROM user_data.favorite_added WHERE link_id = NEW.link_id;
    DELETE FROM user_data.favorite_requests WHERE link_id = NEW.link_id;
    RETURN NULL;
END
$$;
CREATE TRIGGER link_ended AFTER UPDATE OF ended_at ON user_data.links
    FOR EACH ROW WHEN (OLD.ended_at IS NULL AND NEW.ended_at IS NOT NULL) EXECUTE FUNCTION user_data.link_ended();

-- OCENY

CREATE TABLE user_data.ratings (
    media_id   uuid NOT NULL,
    user_id    uuid NOT NULL,
    value      smallint NOT NULL CHECK (value BETWEEN 1 AND 10),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (media_id, user_id)
);
CREATE INDEX ratings_user ON user_data.ratings (user_id);

-- Wyszukiwarka zna tylko średnią i liczbę głosów, a nie to, kto głosował.
CREATE VIEW catalog.community_ratings AS
SELECT media_id, round(avg(value), 1) AS value, count(*)::int AS votes FROM user_data.ratings GROUP BY media_id;
GRANT SELECT ON catalog.community_ratings TO filmodex_search;

-- ZWIĄZEK Z SERWERAMI

-- Utrata przypisania i cofnięcie serwera kończą powiązanie. Pilnuje tego baza, żeby żadna droga tego nie ominęła.
CREATE FUNCTION availability.end_links(instance uuid, person uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE user_data.links SET ended_at = now(), code_hash = NULL
    WHERE instance_id = instance AND ended_at IS NULL AND (person IS NULL OR user_id = person);
    DELETE FROM user_data.account_refs WHERE instance_id = instance AND (person IS NULL OR user_id = person);
$$;
GRANT EXECUTE ON FUNCTION availability.end_links(uuid, uuid) TO filmodex_availability;

CREATE FUNCTION availability.assignment_removed() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM availability.end_links(OLD.instance_id, OLD.user_id);
    RETURN NULL;
END
$$;
CREATE TRIGGER assignment_removed AFTER DELETE ON availability.user_assignments
    FOR EACH ROW EXECUTE FUNCTION availability.assignment_removed();

-- Gdy plik dostaje tytuł od moderatora albo zmienia numer odcinka, historia idzie za nim.
-- Plik bez tytułu niczego nie zmienia, więc utrata dopasowania nie kasuje historii.
CREATE FUNCTION availability.history_follows_copy() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    UPDATE user_data.watch_states SET media_id = NEW.media_id,
        parts = availability.copy_parts(NEW.type, NEW.season_number, NEW.episode_number, NEW.episode_number_end, NEW.air_date, NEW.copy_id)
    WHERE instance_id = NEW.instance_id AND copy_id = NEW.copy_id;
    UPDATE user_data.favorite_states SET media_id = NEW.media_id
    WHERE instance_id = NEW.instance_id AND copy_id = NEW.copy_id AND NEW.type <> 'episode';
    RETURN NULL;
END
$$;
CREATE TRIGGER history_follows_copy AFTER UPDATE ON availability.copies
    FOR EACH ROW WHEN (NEW.media_id IS NOT NULL AND (OLD.media_id, OLD.type, OLD.season_number, OLD.episode_number, OLD.episode_number_end, OLD.air_date)
        IS DISTINCT FROM (NEW.media_id, NEW.type, NEW.season_number, NEW.episode_number, NEW.episode_number_end, NEW.air_date))
    EXECUTE FUNCTION availability.history_follows_copy();

-- Plik, który wraca po skasowaniu śladu. Raz na całą partię, bo przy zwykłym imporcie nie ma tu nic do zrobienia.
CREATE FUNCTION availability.history_finds_copies() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    UPDATE user_data.watch_states w SET media_id = c.media_id,
        parts = availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)
    FROM added c WHERE w.instance_id = c.instance_id AND w.copy_id = c.copy_id AND c.media_id IS NOT NULL;
    UPDATE user_data.favorite_states f SET media_id = c.media_id
    FROM added c WHERE f.instance_id = c.instance_id AND f.copy_id = c.copy_id AND c.media_id IS NOT NULL AND c.type <> 'episode';
    RETURN NULL;
END
$$;
CREATE TRIGGER history_finds_copies AFTER INSERT ON availability.copies
    REFERENCING NEW TABLE AS added FOR EACH STATEMENT EXECUTE FUNCTION availability.history_finds_copies();

-- CO ROLA user_data WIE O SERWERACH: tylko odpowiedzi tych funkcji.

CREATE FUNCTION user_data.servers(viewer uuid) RETURNS TABLE (instance_id uuid, name text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT i.instance_id, i.name FROM availability.user_assignments a JOIN availability.instances i USING (instance_id)
    WHERE a.user_id = viewer AND i.is_active AND i.access_mode = 'assigned'
$$;

CREATE FUNCTION user_data.server_people(instance uuid) RETURNS SETOF uuid
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$ SELECT user_id FROM availability.user_assignments WHERE instance_id = instance $$;

-- Czy ta osoba ma ten serwer. Blokada nie pozwala odebrać jej dostępu w połowie łączenia.
CREATE FUNCTION user_data.lock_assignment(instance uuid, person uuid) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM FROM availability.user_assignments a JOIN availability.instances i USING (instance_id)
    WHERE a.instance_id = instance AND a.user_id = person AND i.is_active AND i.access_mode = 'assigned' FOR KEY SHARE OF a;
    RETURN FOUND;
END
$$;

-- Kopie, o których pisze plugin. Import i moderacja blokują ten sam wiersz, więc tytuł nie zmieni się w trakcie zapisu historii.
CREATE FUNCTION user_data.lock_copies(instance uuid, ids text[]) RETURNS TABLE (copy_id text, type text, media_id uuid, parts text[])
LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' SET lock_timeout = '20s'
AS $$
BEGIN
    PERFORM FROM availability.sync_queues q WHERE q.instance_id = instance FOR SHARE;
    RETURN QUERY SELECT c.copy_id, c.type, c.media_id,
        availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)
    FROM availability.copies c
    WHERE c.instance_id = instance AND c.copy_id = ANY (ids) AND c.removed_at IS NULL AND c.library_id IS NOT NULL;
END
$$;

-- Kopie tytułów na serwerze, do prośby o ulubione.
CREATE FUNCTION user_data.title_copies(instance uuid, titles uuid[]) RETURNS TABLE (media_id uuid, copy_id text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT c.media_id, c.copy_id FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
    WHERE c.instance_id = instance AND c.media_id = ANY (titles) AND c.removed_at IS NULL AND c.type IN ('movie', 'series')
$$;

-- Części tytułu, które ta osoba widzi na stronie i może oznaczyć. Odcinków spoza jej serwerów i spoza listy TVDB tu nie ma.
CREATE FUNCTION user_data.title_parts(viewer uuid, title uuid) RETURNS SETOF text
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT '' FROM catalog.media m WHERE m.media_id = title AND m.type = 'movie' AND m.hidden_at IS NULL
    UNION
    SELECT p.part FROM availability.visible_copies(viewer) v JOIN availability.copies c USING (instance_id, copy_id)
    CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) p(part)
    WHERE v.media_id = title AND c.type = 'episode'
    UNION
    SELECT p.part FROM catalog.known_episodes e
    CROSS JOIN LATERAL (VALUES (e.season_number || 'x' || e.episode_number), (availability.day_part(e.air_date))) p(part)
    WHERE e.media_id = title AND e.air_date <= (now() AT TIME ZONE 'UTC')::date
$$;

-- Odcinki, które trzeba obejrzeć, żeby serial był obejrzany. Zwykle to wyemitowane odcinki z listy TVDB, bez specjalnych (list).
-- Gdy listy nie ma albo serwer numeruje inaczej, liczą się odcinki na serwerach tej osoby (files). Zasada jest ta sama co na stronie serialu (Seasons.Compare).
-- elsewhere: osoba nie ma już żadnego serwera z tym serialem. Tej liczby nie wolno pokazać, bo zdradziłaby cudzy serwer.
-- parts to różne zapisy tego samego odcinka. Wystarczy dowolny.
CREATE FUNCTION user_data.episodes_due(people uuid[], titles uuid[]) RETURNS TABLE (user_id uuid, media_id uuid, episode text, parts text[], basis text)
LANGUAGE sql STABLE SECURITY DEFINER ROWS 10000 SET search_path = '' SET jit = off
AS $$
    WITH unusual AS MATERIALIZED (
        SELECT s.instance_id, s.copy_id FROM availability.copies s
        WHERE s.media_id = ANY (titles) AND s.type = 'series' AND s.display_order NOT IN ('aired', 'official', 'default')
    ), files AS MATERIALIZED (
        SELECT p.user_id, c.media_id, part.part, bool_and(((c.instance_id, c.series_copy_id) IN (SELECT * FROM unusual)) IS NOT TRUE) AS usual
        FROM unnest(people) p(user_id)
        CROSS JOIN LATERAL availability.visible_copies(p.user_id) v
        JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
        CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) part(part)
        WHERE v.media_id = ANY (titles) AND c.type = 'episode' AND c.season_number IS DISTINCT FROM 0
        GROUP BY 1, 2, 3
    ), known AS MATERIALIZED (
        SELECT e.media_id, e.season_number || 'x' || e.episode_number AS episode, e.air_date,
            CASE WHEN e.air_date IS NOT NULL AND count(*) OVER (PARTITION BY e.media_id, e.air_date) = 1 THEN availability.day_part(e.air_date) END AS dated
        FROM catalog.known_episodes e WHERE e.season_number > 0 AND e.media_id = ANY (titles)
    ), judged AS (
        SELECT f.user_id, f.media_id, bool_and(f.usual) AND count(k.media_id) * 2 >= count(*) AS fits
        FROM files f LEFT JOIN (SELECT media_id, episode AS part FROM known UNION ALL SELECT media_id, dated FROM known WHERE dated IS NOT NULL) k
            ON k.media_id = f.media_id AND k.part = f.part
        GROUP BY 1, 2
    ), listed AS MATERIALIZED (
        SELECT p.user_id, k.media_id, k.episode, array_remove(ARRAY[k.episode, k.dated], NULL) AS parts
        FROM unnest(people) p(user_id) CROSS JOIN known k LEFT JOIN judged j ON j.user_id = p.user_id AND j.media_id = k.media_id
        WHERE k.air_date < (now() AT TIME ZONE 'UTC')::date AND coalesce(j.fits, true)
    ), nowhere AS MATERIALIZED (
        SELECT p.user_id, t.media_id FROM unnest(people) p(user_id) CROSS JOIN unnest(titles) t(media_id)
        EXCEPT SELECT DISTINCT user_id, media_id FROM listed
        EXCEPT SELECT DISTINCT user_id, media_id FROM files
    )
    SELECT user_id, media_id, episode, parts, 'list' FROM listed
    UNION ALL
    SELECT f.user_id, f.media_id, f.part, ARRAY[f.part], 'files' FROM files f
    WHERE NOT EXISTS (SELECT FROM listed l WHERE l.user_id = f.user_id AND l.media_id = f.media_id)
    UNION ALL
    SELECT DISTINCT n.user_id, n.media_id, part.part, ARRAY[part.part], 'elsewhere'
    FROM nowhere n JOIN availability.copies c ON c.media_id = n.media_id AND c.removed_at IS NULL AND c.type = 'episode' AND c.season_number IS DISTINCT FROM 0
    JOIN availability.instances i ON i.instance_id = c.instance_id AND i.is_active
    CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) part(part)
$$;

GRANT EXECUTE ON FUNCTION user_data.servers(uuid), user_data.server_people(uuid), user_data.lock_assignment(uuid, uuid), user_data.lock_copies(uuid, text[]),
    user_data.title_copies(uuid, uuid[]), user_data.title_parts(uuid, uuid), user_data.episodes_due(uuid[], uuid[]) TO filmodex_user_data;
