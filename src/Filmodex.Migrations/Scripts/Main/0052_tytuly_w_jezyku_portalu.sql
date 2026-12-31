-- TYTUŁY W JĘZYKU PORTALU

-- Wersje tytułu z TMDB: polska, angielska i oryginalna. Tylko prawdziwe: gdy TMDB nie ma tłumaczenia, wiersza nie ma.
-- Dane z serwerów i ręczne poprawki są osobno, w media_titles i media.original_title.
CREATE TABLE catalog.tmdb_names (
    media_id     uuid NOT NULL REFERENCES catalog.media ON DELETE CASCADE,
    kind         text NOT NULL CHECK (kind IN ('pl', 'en', 'original')),
    -- Język tego tytułu. Przy oryginalnym to język oryginału, np. "fr". NULL, gdy TMDB go nie podaje.
    language     text CHECK (language ~ '^[a-z]{2,3}$'),
    title        text NOT NULL CHECK (title <> ''),
    search_title text GENERATED ALWAYS AS (catalog.search_text(title)) STORED,
    PRIMARY KEY (media_id, kind)
);
CREATE INDEX tmdb_names_search_title ON catalog.tmdb_names USING gin (search_title catalog.gin_trgm_ops);

-- Oryginalny tytuł części kolekcji i tytułu z prośby, zanim trafią do katalogu.
ALTER TABLE catalog.collection_parts ADD COLUMN original_title text;
ALTER TABLE catalog.asked_titles ADD COLUMN original_title text;

-- Kolejność wersji, którą ułożył użytkownik. portal: nic nie ustawił. Obok języka strony, bo oba dotyczą też maili i kalendarza.
ALTER TABLE user_data.mail_preferences ADD COLUMN titles text NOT NULL DEFAULT 'portal'
    CHECK (titles IN ('portal', 'pl,en,original', 'pl,original,en', 'en,pl,original', 'en,original,pl', 'original,pl,en', 'original,en,pl'));

-- WYBÓR TYTUŁU

-- Czy tytuł jest zapisany alfabetem łacińskim. Cyfry i znaki przestankowe nie przeszkadzają.
CREATE FUNCTION catalog.is_latin(value text) RETURNS boolean
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN value !~ '[\u0370-\u1DFF\u2C00-\u2C5F\u2C80-\u2DFF\u2E80-\uA71F\uA800-\uAB2F\uAB70-\uD7FF\uF900-\uFAFF\uFB07-\uFDFF\uFE70-\uFEFE\uFF66-\uFFDC\U00010000-\U0001CFFF\U0001E100-\U0001EFFF\U00020000-\U0003FFFF]';

-- Jedyna reguła wyboru. wanted to język strony (pl, en) albo kolejność ułożona przez użytkownika.
-- Język strony: ta wersja, potem oryginał zapisany alfabetem łacińskim, angielski, jakikolwiek inny, a oryginał w innym alfabecie na samym końcu.
-- Kolejność użytkownika: pierwsza wersja, która istnieje. Oryginał liczy się wtedy w każdym alfabecie.
-- other: tytuł, o którym nie wiadomo, w jakim jest języku.
CREATE FUNCTION catalog.best_title(wanted text, pl text, en text, original text, other text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE wanted
    WHEN 'pl' THEN coalesce(pl, CASE WHEN catalog.is_latin(original) THEN original END, en, other, original)
    WHEN 'pl,en,original' THEN coalesce(pl, en, original, other)
    WHEN 'pl,original,en' THEN coalesce(pl, original, en, other)
    WHEN 'en,pl,original' THEN coalesce(en, pl, original, other)
    WHEN 'en,original,pl' THEN coalesce(en, original, pl, other)
    WHEN 'original,pl,en' THEN coalesce(original, pl, en, other)
    WHEN 'original,en,pl' THEN coalesce(original, en, pl, other)
    ELSE coalesce(en, CASE WHEN catalog.is_latin(original) THEN original END, pl, other, original) END;

-- Tytuły gotowe do pokazania. Listy sortują po nich dziesiątki tysięcy tytułów, więc nie liczą ich za każdym razem.
-- Zmieniają je tylko wyzwalacze i funkcje z tego pliku.
CREATE TABLE catalog.shown_titles (
    media_id       uuid PRIMARY KEY REFERENCES catalog.media ON DELETE CASCADE,
    -- Dla tych, którzy nie ułożyli kolejności: tytuł na stronie po polsku i po angielsku. Coś jest zawsze.
    pl             text NOT NULL,
    en             text NOT NULL,
    -- Prawdziwe wersje. NULL, gdy takiej nie ma.
    own_pl         text,
    own_en         text,
    original_title text
);
GRANT SELECT ON catalog.shown_titles TO filmodex_search;

-- To samo co best_title, ale z gotowych odpowiedzi. Parametr wanted jest tu użyty raz, bo tylko wtedy baza wstawia tę funkcję wprost do zapytania.
CREATE FUNCTION catalog.title_in(wanted text, pl text, en text, own_pl text, own_en text, original text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE wanted
    WHEN 'pl' THEN pl
    WHEN 'pl,en,original' THEN coalesce(own_pl, own_en, original, pl)
    WHEN 'pl,original,en' THEN coalesce(own_pl, original, own_en, pl)
    WHEN 'en,pl,original' THEN coalesce(own_en, own_pl, original, pl)
    WHEN 'en,original,pl' THEN coalesce(own_en, original, own_pl, pl)
    WHEN 'original,pl,en' THEN coalesce(original, own_pl, own_en, pl)
    WHEN 'original,en,pl' THEN coalesce(original, own_en, own_pl, pl)
    ELSE en END;

-- Według czego wybrać tytuł dla tej osoby: jej kolejność albo pl i en. Inny język strony niż polski to angielski, a bez podanego liczy się ostatni język strony tej osoby.
CREATE FUNCTION catalog.titles_for(person uuid, lang text) RETURNS text
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT coalesce(nullif(p.titles, 'portal'), CASE WHEN lang IN ('pl', 'en') THEN lang WHEN lang <> '' THEN 'en' END, p.language, 'pl')
    FROM (SELECT 1) one LEFT JOIN user_data.mail_preferences p ON p.user_id = person
$$;

-- Tytuł jednego filmu albo serialu. Długie listy łączą się z shown_titles same (MovieSearch.BestTitle).
CREATE FUNCTION catalog.shown_title(media uuid, wanted text) RETURNS text
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$ SELECT catalog.title_in(wanted, s.pl, s.en, s.own_pl, s.own_en, s.original_title) FROM catalog.shown_titles s WHERE s.media_id = media $$;

-- Ten sam tytuł mimo innej wielkości liter, kresek i znaków przestankowych. Po uproszczeniu może nie zostać nic.
CREATE FUNCTION catalog.same_title(a text, b text) RETURNS boolean
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN lower(a) = lower(b) OR catalog.search_text(a) <> '' AND catalog.search_text(a) = catalog.search_text(b);

-- Liczy shown_titles od nowa dla podanych tytułów. Pierwszeństwo: moderator, TMDB, serwer.
-- Gdy TMDB zna tytuł, nazwa z serwera nie jest nazwą filmu. Widać ją tylko przy tym serwerze (availability.server_titles), a szukać można po niej dalej.
CREATE FUNCTION catalog.refresh_titles(ids uuid[]) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
    WITH tmdb AS MATERIALIZED (
        SELECT media_id, max(title) FILTER (WHERE kind = 'pl') AS pl, max(title) FILTER (WHERE kind = 'en') AS en, max(title) FILTER (WHERE kind = 'original') AS original
        FROM catalog.tmdb_names WHERE media_id = ANY (ids) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1) GROUP BY media_id
    ), grouped AS (
        SELECT t.media_id, max(t.title) FILTER (WHERE t.source = 'manual' AND t.language = 'pl') AS manual_pl, max(t.title) FILTER (WHERE t.source = 'manual' AND t.language = 'en') AS manual_en,
            -- Moderator nie podał języka, więc jego tytuł zastępuje każdy inny.
            max(t.title) FILTER (WHERE t.source = 'manual' AND t.language = 'und') AS manual,
            max(t.title) FILTER (WHERE t.language = 'pl') AS pl, max(t.title) FILTER (WHERE t.language = 'en') AS en,
            (array_agg(t.title ORDER BY t.source = 'manual' DESC, t.language = 'pl' DESC, t.language = 'en' DESC, t.language))[1] AS other
        FROM catalog.media_titles t WHERE t.media_id = ANY (ids) AND (t.source = 'manual' OR t.media_id NOT IN (SELECT media_id FROM tmdb)) GROUP BY t.media_id
    ), best AS MATERIALIZED (
        SELECT m.media_id, CASE WHEN 'originalTitle' = ANY (m.manual_fields) THEN m.original_title ELSE coalesce(n.original, m.original_title) END AS original,
            coalesce(t.manual_pl, t.manual, n.pl, t.pl) AS pl, coalesce(t.manual_en, t.manual, n.en, t.en) AS en, t.other
        FROM catalog.media m LEFT JOIN tmdb n USING (media_id) LEFT JOIN grouped t USING (media_id)
        WHERE m.media_id = ANY (ids)
    ), gone AS (
        DELETE FROM catalog.shown_titles s USING best b WHERE s.media_id = b.media_id AND coalesce(b.pl, b.en, b.original, b.other) IS NULL
    )
    INSERT INTO catalog.shown_titles AS s (media_id, pl, en, own_pl, own_en, original_title)
    SELECT media_id, catalog.best_title('pl', pl, en, original, other), catalog.best_title('en', pl, en, original, other), pl, en, original
    FROM best WHERE coalesce(pl, en, original, other) IS NOT NULL ORDER BY media_id
    ON CONFLICT (media_id) DO UPDATE SET pl = excluded.pl, en = excluded.en, own_pl = excluded.own_pl, own_en = excluded.own_en, original_title = excluded.original_title
    WHERE (s.pl, s.en, s.own_pl, s.own_en, s.original_title) IS DISTINCT FROM (excluded.pl, excluded.en, excluded.own_pl, excluded.own_en, excluded.original_title);
$$;

-- Jak ten film albo serial nazywają serwery, które ta osoba widzi. Innych nazw portal jej nie podaje.
CREATE FUNCTION availability.server_titles(viewer uuid, media uuid) RETURNS TABLE (instance_id uuid, title text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT DISTINCT v.instance_id, x.title FROM availability.visible_copies(viewer) v JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
    LEFT JOIN availability.copies s ON s.instance_id = c.instance_id AND s.copy_id = c.series_copy_id
    CROSS JOIN LATERAL (SELECT CASE WHEN c.type = 'episode' THEN s.source_title ELSE c.source_title END AS title) x
    WHERE v.media_id = media AND x.title IS NOT NULL
$$;
REVOKE EXECUTE ON FUNCTION availability.server_titles(uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION availability.server_titles(uuid, uuid) TO filmodex_search;

-- Usuwa wersje z TMDB, które należą do innego numeru albo są za stare. NULL: sprawdza wszystkie.
CREATE FUNCTION catalog.tidy_names(ids uuid[]) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    old uuid[];
BEGIN
    WITH gone AS (
        DELETE FROM catalog.tmdb_names n WHERE (ids IS NULL OR n.media_id = ANY (ids)) AND NOT EXISTS (
            SELECT FROM catalog.vod_checks c JOIN catalog.tmdb_lookups l USING (media_id, lookup) WHERE c.media_id = n.media_id AND c.found AND c.checked_at > (SELECT catalog.tmdb_since()))
        RETURNING n.media_id
    ) SELECT array_agg(DISTINCT media_id) INTO old FROM gone;
    IF old IS NOT NULL THEN PERFORM catalog.refresh_titles(old); END IF;
END
$$;

-- Zapisuje wersje z odpowiedzi TMDB: pl, en, original i language. Bez żadnej z nich usuwa zapisane.
CREATE FUNCTION catalog.save_names(filled uuid, data jsonb) RETURNS void
LANGUAGE sql
AS $$
    DELETE FROM catalog.tmdb_names n WHERE n.media_id = filled AND (data->>n.kind) IS NULL;
    INSERT INTO catalog.tmdb_names AS n (media_id, kind, language, title)
    SELECT filled, k.kind, k.language, data->>k.kind FROM (VALUES ('pl', 'pl'), ('en', 'en'), ('original', data->>'language')) k(kind, language) WHERE data->>k.kind IS NOT NULL
    ON CONFLICT (media_id, kind) DO UPDATE SET language = excluded.language, title = excluded.title WHERE (n.language, n.title) IS DISTINCT FROM (excluded.language, excluded.title);
    SELECT catalog.refresh_titles(ARRAY[filled]);
$$;

-- WYZWALACZE

-- Cokolwiek zmieni tytuł, shown_titles zmienia się w tej samej transakcji. Raz na polecenie, bo import zapisuje setki wierszy naraz.
CREATE FUNCTION catalog.titles_changed() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    ids uuid[] := ARRAY(SELECT DISTINCT media_id FROM changed);
BEGIN
    IF ids = '{}' THEN RETURN NULL; END IF;
    -- Inny numer to inny tytuł w TMDB, więc jego wersje przestają pasować.
    IF TG_TABLE_NAME = 'external_ids' THEN PERFORM catalog.tidy_names(ids); ELSE PERFORM catalog.refresh_titles(ids); END IF;
    RETURN NULL;
END
$$;
CREATE FUNCTION catalog.original_changed() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    ids uuid[] := ARRAY(SELECT n.media_id FROM newer n JOIN older o USING (media_id) WHERE n.original_title IS DISTINCT FROM o.original_title
        OR ('originalTitle' = ANY (n.manual_fields)) <> ('originalTitle' = ANY (o.manual_fields)));
BEGIN
    IF ids <> '{}' THEN PERFORM catalog.refresh_titles(ids); END IF;
    RETURN NULL;
END
$$;
-- Wyłączone TMDB: jego wersje znikają z widoku, ale zostają zapisane, tak jak reszta danych z TMDB.
CREATE FUNCTION catalog.names_switched() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
BEGIN
    PERFORM catalog.refresh_titles(ARRAY(SELECT DISTINCT media_id FROM catalog.tmdb_names));
    RETURN NULL;
END
$$;
CREATE TRIGGER titles_added AFTER INSERT ON catalog.media_titles REFERENCING NEW TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION catalog.titles_changed();
CREATE TRIGGER titles_edited AFTER UPDATE ON catalog.media_titles REFERENCING NEW TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION catalog.titles_changed();
CREATE TRIGGER titles_removed AFTER DELETE ON catalog.media_titles REFERENCING OLD TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION catalog.titles_changed();
CREATE TRIGGER original_edited AFTER UPDATE ON catalog.media REFERENCING OLD TABLE AS older NEW TABLE AS newer FOR EACH STATEMENT EXECUTE FUNCTION catalog.original_changed();
CREATE TRIGGER ids_added AFTER INSERT ON catalog.external_ids REFERENCING NEW TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION catalog.titles_changed();
CREATE TRIGGER ids_edited AFTER UPDATE ON catalog.external_ids REFERENCING NEW TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION catalog.titles_changed();
CREATE TRIGGER ids_removed AFTER DELETE ON catalog.external_ids REFERENCING OLD TABLE AS changed FOR EACH STATEMENT EXECUTE FUNCTION catalog.titles_changed();
CREATE TRIGGER names_switched AFTER UPDATE OF enabled ON catalog.vod_settings FOR EACH ROW WHEN (OLD.enabled IS DISTINCT FROM NEW.enabled) EXECUTE FUNCTION catalog.names_switched();

-- Wszystkie wersje tytułów. Szukamy po każdej, bez względu na to, którą widać.
CREATE VIEW catalog.searched_titles AS
SELECT t.media_id, t.search_title, t.title FROM catalog.media_titles t JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL
UNION ALL SELECT m.media_id, m.search_title, m.original_title FROM catalog.media m WHERE m.hidden_at IS NULL AND m.search_title IS NOT NULL
UNION ALL SELECT n.media_id, n.search_title, n.title FROM catalog.tmdb_names n JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL AND (SELECT enabled FROM catalog.vod_settings LIMIT 1)
    -- Ten sam tekst co w oryginalnym tytule już tu jest, a szukanie z literówką czyta wszystkie.
    AND n.search_title IS DISTINCT FROM m.search_title;
GRANT SELECT ON catalog.searched_titles TO filmodex_search;

REVOKE EXECUTE ON FUNCTION catalog.titles_for(uuid, text), catalog.shown_title(uuid, text), catalog.refresh_titles(uuid[]), catalog.tidy_names(uuid[]), catalog.save_names(uuid, jsonb),
    catalog.titles_changed(), catalog.original_changed(), catalog.names_switched() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.is_latin(text), catalog.best_title(text, text, text, text, text), catalog.title_in(text, text, text, text, text, text), catalog.same_title(text, text),
    catalog.titles_for(uuid, text), catalog.shown_title(uuid, text) TO filmodex_search, filmodex_catalog;
GRANT EXECUTE ON FUNCTION catalog.refresh_titles(uuid[]), catalog.tidy_names(uuid[]), catalog.save_names(uuid, jsonb) TO filmodex_catalog;

-- WIDOKI I FUNKCJE, KTÓRE DOTĄD SAME WYBIERAŁY TYTUŁ. Poza tytułem bez zmian.

CREATE OR REPLACE VIEW catalog.asked AS
SELECT a.asked_id, coalesce(m.type, t.type) AS type, t.tmdb_id, coalesce(t.imdb_id, a.imdb_id) AS imdb_id, m.media_id,
    t.wanted_at IS NOT NULL AND s.may_ask AS waiting, t.poster_next_at IS NOT NULL AND s.may_ask AS poster_waiting, live.checked_at IS NOT NULL AS checked, coalesce(live.found, false) AS found,
    coalesce(m.title_pl, live.title_pl) AS title_pl, coalesce(m.title_en, live.title_en) AS title_en, coalesce(m.year, live.year) AS year,
    coalesce(live.seasons, '[]') AS seasons, m.cover, live.poster_at, t.asked_id AS poster_id, CASE WHEN m.media_id IS NULL THEN live.own_pl ELSE m.own_pl END AS own_pl, CASE WHEN m.media_id IS NULL THEN live.own_en ELSE m.own_en END AS own_en,
    CASE WHEN m.media_id IS NULL THEN live.original_title ELSE m.original_title END AS original_title
FROM catalog.asked_titles a
JOIN catalog.asked_titles t ON t.asked_id = coalesce(a.same_as, a.asked_id)
-- Krótkiej przerwy po błędzie nie traktujemy jak wyłączenia.
CROSS JOIN (SELECT enabled AND NOT paused AND coalesce(paused_until <= now() + interval '1 minute', true) AS may_ask FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN LATERAL (
    SELECT t.checked_at, t.found, t.year,
        catalog.best_title('pl', t.title_pl, t.title_en, t.original_title, NULL) AS title_pl, catalog.best_title('en', t.title_pl, t.title_en, t.original_title, NULL) AS title_en,
        t.title_pl AS own_pl, t.title_en AS own_en, t.original_title, t.seasons, t.poster_at
    WHERE t.checked_at > (SELECT catalog.tmdb_since()) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1)
) live ON true
LEFT JOIN LATERAL (
    SELECT m.media_id, m.type, m.year, s.pl AS title_pl, s.en AS title_en, s.own_pl, s.own_en, s.original_title,
        (SELECT c.sha256 FROM catalog.covers c WHERE c.sha256 = m.cover_sha256 AND c.data IS NOT NULL) AS cover
    FROM catalog.external_ids e JOIN catalog.media m USING (media_id) JOIN catalog.shown_titles s USING (media_id)
    WHERE m.hidden_at IS NULL AND (t.type IS NULL OR e.type = t.type)
        AND (e.provider = 'tmdb' AND e.value = t.tmdb_id::text OR e.provider = 'imdb' AND e.value = coalesce(t.imdb_id, a.imdb_id))
    ORDER BY e.provider = 'tmdb' DESC LIMIT 1
) m ON true;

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
    WHERE c.checked_at > (SELECT catalog.tmdb_since()) AND p.collection_id IN (SELECT collection_id FROM titles)
)
SELECT coalesce(p.collection_id, t.collection_id) AS collection_id, coalesce(p.tmdb_id, t.tmdb_id) AS tmdb_id, t.media_id, p.position,
    catalog.best_title('pl', p.title_pl, p.title_en, p.original_title, NULL) AS title_pl, catalog.best_title('en', p.title_pl, p.title_en, p.original_title, NULL) AS title_en,
    p.released, coalesce(extract(year FROM p.released)::integer, t.year) AS year,
    p.collection_id IS NOT NULL AND (p.released IS NULL OR p.released > current_date) AS announced,
    t.collection_name, p.title_pl AS own_pl, p.title_en AS own_en, p.original_title
FROM parts p FULL JOIN titles t ON t.collection_id = p.collection_id AND t.tmdb_id = p.tmdb_id;

CREATE OR REPLACE FUNCTION user_data.notice_rows(person uuid) RETURNS TABLE (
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
        coalesce(catalog.title_in(wanted.pl, t.title_pl, t.title_en, t.own_pl, t.own_en, t.original_title), w.title_pl), coalesce(catalog.title_in(wanted.en, t.title_pl, t.title_en, t.own_pl, t.own_en, t.original_title), w.title_en), coalesce(t.year, w.year), t.imdb_id, t.tmdb_id, r.seasons, r.reason,
        CASE WHEN n.kind = 'moderation' THEN (SELECT p.amount FROM pending p) ELSE n.amount END,
        n.season, n.episode, n.episode_end, n.premiere, n.day, n.old_day, own.list_id, own.name
    -- Starszych niż 5000 ostatnich nie liczymy: dzwonek jest na każdej stronie.
    FROM (SELECT * FROM user_data.notices WHERE user_id = person ORDER BY created_at DESC LIMIT 5000) n CROSS JOIN me
    -- Obie kolumny są już według wyboru tej osoby, więc portal i mail tylko biorą tę w swoim języku.
    CROSS JOIN (SELECT catalog.titles_for(person, 'pl') AS pl, catalog.titles_for(person, 'en') AS en) wanted
    LEFT JOIN availability.instances i ON i.instance_id = n.instance_id
    LEFT JOIN user_data.lists own ON own.list_id = n.list_id AND own.user_id = person
    LEFT JOIN user_data.requests r ON r.request_id = n.request_id
    LEFT JOIN catalog.asked t ON t.asked_id = r.asked_id
    LEFT JOIN LATERAL (
        SELECT catalog.title_in(wanted.pl, s.pl, s.en, s.own_pl, s.own_en, s.original_title) AS title_pl, catalog.title_in(wanted.en, s.pl, s.en, s.own_pl, s.own_en, s.original_title) AS title_en, m.year
        FROM catalog.media m JOIN catalog.shown_titles s USING (media_id) WHERE m.media_id = n.media_id AND m.hidden_at IS NULL
    ) w ON true
    WHERE CASE
        WHEN n.kind LIKE 'request\_%' THEN n.instance_id IN (SELECT instance_id FROM mine) AND EXISTS (SELECT FROM user_data.request_people p WHERE p.request_id = n.request_id AND p.user_id = person)
        WHEN n.kind IN ('premiere', 'date_moved', 'in_subscription') THEN w.title_en IS NOT NULL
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

CREATE OR REPLACE FUNCTION user_data.newsletter_news(chosen uuid[], since timestamptz, until timestamptz, places uuid[], show_max integer) RETURNS TABLE (
    media_id uuid, type text, title_pl text, title_en text, year integer, servers text[], episodes integer, seasons integer[], cover text, arrived_at timestamptz, total integer)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = '' SET jit = off
AS $$
    WITH candidates AS MATERIALIZED (
        SELECT DISTINCT c.media_id FROM availability.copies c
        WHERE c.arrived_at > $2 AND c.arrived_at <= $3 AND c.media_id IS NOT NULL AND c.removed_at IS NULL AND c.type <> 'series'
            AND c.instance_id = ANY ($4) AND ($1 IS NULL OR c.media_id = ANY ($1))
    ), files AS (
        SELECT c.media_id, c.season_number AS season, c.type, min(coalesce(c.arrived_at, '-infinity')) AS arrived, array_agg(DISTINCT c.instance_id) AS here
        FROM candidates n JOIN availability.copies c USING (media_id) JOIN availability.libraries l USING (instance_id, library_id)
        WHERE c.removed_at IS NULL AND c.type <> 'series' AND c.instance_id = ANY ($4)
        GROUP BY c.media_id, c.type, c.season_number, c.episode_number,
            CASE WHEN c.type = 'episode' AND c.episode_number IS NULL THEN coalesce(c.air_date::text, c.episode_title, c.copy_id) END
    ), fresh AS (
        SELECT f.media_id, max(f.arrived) AS arrived,
            array_agg(DISTINCT f.season) FILTER (WHERE f.type = 'episode' AND f.season IS NOT NULL) AS seasons, array_agg(DISTINCT h.id) AS here,
            -- Odcinek z kilku serwerów ma tu kilka wierszy, a liczy się raz.
            (count(*) FILTER (WHERE f.type = 'episode' AND h.number = 1))::integer AS episodes
        FROM files f CROSS JOIN LATERAL unnest(f.here) WITH ORDINALITY h(id, number) WHERE f.arrived > $2 AND f.arrived <= $3 GROUP BY f.media_id
    ), listed AS (
        SELECT f.*, m.type, m.year, m.cover_sha256, count(*) OVER ()::integer AS total, row_number() OVER (ORDER BY array_position($1, f.media_id), f.arrived DESC, f.media_id) AS place
        FROM fresh f JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL
    )
    SELECT l.media_id, l.type,
        s.pl, s.en,
        l.year, ARRAY(SELECT i.name FROM availability.instances i WHERE i.instance_id = ANY (l.here) ORDER BY i.name), l.episodes, coalesce(l.seasons, '{}'),
        (SELECT c.sha256 FROM catalog.covers c WHERE c.sha256 = l.cover_sha256 AND c.data IS NOT NULL), l.arrived, l.total
    FROM listed l JOIN catalog.shown_titles s USING (media_id) WHERE l.place <= $5 ORDER BY l.place
$$;

CREATE OR REPLACE FUNCTION availability.newsletter_titles(mail uuid) RETURNS TABLE (
    media_id uuid, type text, title_pl text, title_en text, year integer, servers text[], episodes integer, seasons integer[], cover text, arrived_at timestamptz, total integer)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT t.media_id, t.type, catalog.title_in(catalog.titles_for(m.user_id, 'pl'), s.pl, s.en, s.own_pl, s.own_en, s.original_title), catalog.title_in(catalog.titles_for(m.user_id, 'en'), s.pl, s.en, s.own_pl, s.own_en, s.original_title),
        t.year, t.servers, t.episodes, t.seasons, t.cover, t.arrived_at, t.total
    FROM user_data.newsletter_mails m JOIN user_data.newsletters n USING (newsletter_id)
    CROSS JOIN LATERAL user_data.newsletter_news(n.titles, n.since, n.until, user_data.newsletter_servers(m.user_id), n.show_max) t JOIN catalog.shown_titles s ON s.media_id = t.media_id
    WHERE m.mail_id = mail AND m.user_id IS NOT NULL
$$;

-- KWARANTANNA

-- Tytuł dodany przez portal czeka na odpowiedź TMDB i plakat. Do tego czasu jest ukryty tak samo jak po wyłączeniu TMDB (away), więc nie ma go nigdzie poza kolekcją i dziełem, które go dodały.
-- Znacznik zdejmujemy raz: tytuł, który już było widać, nie wraca do kwarantanny. Tytuły sprzed tej migracji go nie mają.
ALTER TABLE catalog.media ADD COLUMN incomplete boolean NOT NULL DEFAULT false;
CREATE INDEX media_incomplete ON catalog.media (media_id) WHERE incomplete;

-- Pokazuje tytuły, które mają już komplet. NULL: sprawdza wszystkie. Brak plakatu to też komplet, jeśli jest pewny: TMDB go nie podało albo nie da się go odczytać.
CREATE FUNCTION catalog.complete_titles(ids uuid[]) RETURNS void
LANGUAGE sql
AS $$
    UPDATE catalog.media m SET incomplete = false, hidden_at = NULL, away = false
    WHERE m.incomplete AND m.away AND (ids IS NULL OR m.media_id = ANY (ids)) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1) AND m.tmdb_at > (SELECT catalog.tmdb_since())
        AND (m.poster_next_at IS NULL OR 'cover' = ANY (m.manual_fields)) AND EXISTS (SELECT FROM catalog.vod_checks c WHERE c.media_id = m.media_id AND c.found AND c.checked_at IS NOT NULL);
$$;
GRANT EXECUTE ON FUNCTION catalog.complete_titles(uuid[]) TO filmodex_catalog;

-- O tytuł z kwarantanny ktoś poprosił albo właśnie przyszedł z serwera. Nie ma już na co czekać.
CREATE FUNCTION catalog.leave_quarantine() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    NEW.incomplete := false;
    IF NEW.added_by = 'request' AND NEW.away AND NEW.tmdb_at > (SELECT catalog.tmdb_since()) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1) THEN
        NEW.hidden_at := NULL;
        NEW.away := false;
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER leave_quarantine BEFORE UPDATE OF added_by ON catalog.media FOR EACH ROW
    WHEN (OLD.incomplete AND NEW.added_by IS DISTINCT FROM OLD.added_by AND (NEW.added_by IS NULL OR NEW.added_by = 'request')) EXECUTE FUNCTION catalog.leave_quarantine();

CREATE OR REPLACE FUNCTION catalog.tmdb_switched() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(7311592029);
    IF NEW.enabled THEN
        UPDATE catalog.media SET hidden_at = NULL, away = false WHERE away AND NOT incomplete AND tmdb_at > (SELECT catalog.tmdb_since());
        PERFORM catalog.complete_titles(NULL);
    ELSE
        UPDATE catalog.media SET hidden_at = now(), away = true WHERE from_tmdb AND hidden_at IS NULL;
    END IF;
    RETURN NULL;
END
$$;

-- Tytuł spoza serwerów bez polskiej i angielskiej wersji dostaje oryginalną jako tytuł w nieznanym języku, a nie jako tłumaczenie.
CREATE OR REPLACE FUNCTION catalog.add_title(kind text, tmdb integer, imdb text, pl text, en text, title_year integer, premiere date, announced boolean,
    origin text, collection integer, fetched timestamptz) RETURNS uuid
LANGUAGE plpgsql
AS $$
DECLARE
    title uuid;
    first text := coalesce((SELECT a.original_title FROM catalog.asked_titles a WHERE a.type = kind AND a.tmdb_id = tmdb),
        CASE WHEN kind = 'movie' THEN (SELECT p.original_title FROM catalog.collection_parts p WHERE p.tmdb_id = tmdb AND p.original_title IS NOT NULL LIMIT 1) END);
BEGIN
    -- Ta sama blokada co przy imporcie (CatalogRules.Lock), więc dwie prośby naraz dadzą jeden wpis.
    PERFORM pg_advisory_xact_lock(7311592029);
    IF tmdb IS NULL OR coalesce(pl, en, first) IS NULL OR catalog.known_title(kind, tmdb, imdb) IS NOT NULL THEN RETURN NULL; END IF;
    title := uuidv7();
    INSERT INTO catalog.media (media_id, type, year, from_tmdb, added_by, part_of, tmdb_at, released, is_announcement, original_title, incomplete, hidden_at, away)
    VALUES (title, kind, coalesce(extract(year FROM premiere)::integer, title_year), true, origin, collection, fetched, premiere, announced, first,
        origin <> 'request', CASE WHEN origin <> 'request' THEN now() END, origin <> 'request');
    INSERT INTO catalog.external_ids (type, provider, value, media_id)
    SELECT kind, provider, value, title FROM (VALUES ('tmdb', tmdb::text), ('imdb', imdb)) i(provider, value) WHERE value IS NOT NULL;
    INSERT INTO catalog.media_titles (media_id, language, title, source)
    SELECT title, language, name, 'tmdb' FROM (VALUES ('pl', pl), ('en', en), ('und', CASE WHEN pl IS NULL AND en IS NULL THEN first END)) n(language, name) WHERE name IS NOT NULL;
    RETURN title;
END
$$;

CREATE OR REPLACE FUNCTION catalog.fill_title(filled uuid, data jsonb) RETURNS void
LANGUAGE sql
AS $$
    UPDATE catalog.media SET tmdb_at = now(), updated_at = now(), released = (data->>'released')::date,
        original_title = CASE WHEN 'originalTitle' = ANY (manual_fields) THEN original_title ELSE data->>'original' END,
        year = CASE WHEN 'year' = ANY (manual_fields) THEN year ELSE extract(year FROM (data->>'released')::date)::integer END,
        end_year = CASE WHEN 'endYear' = ANY (manual_fields) THEN end_year ELSE (data->>'endYear')::integer END,
        series_status = CASE WHEN 'seriesStatus' = ANY (manual_fields) THEN series_status ELSE data->>'status' END,
        runtime_minutes = CASE WHEN 'runtimeMinutes' = ANY (manual_fields) THEN runtime_minutes ELSE (data->>'runtime')::integer END,
        is_announcement = CASE WHEN 'announcement' = ANY (manual_fields) THEN is_announcement ELSE coalesce((data->>'released')::date > current_date, true) END,
        hidden_at = CASE WHEN incomplete OR NOT away THEN hidden_at END, away = away AND incomplete,
        cover_sha256 = CASE WHEN 'cover' = ANY (manual_fields) OR data->>'poster' IS NOT NULL THEN cover_sha256 END,
        poster_next_at = CASE WHEN data->>'poster' IS NULL OR 'cover' = ANY (manual_fields) OR poster_path = data->>'poster' AND cover_sha256 IS NOT NULL THEN NULL ELSE now() END,
        poster_path = data->>'poster', poster_tries = 0
    WHERE media_id = filled AND from_tmdb;
    DELETE FROM catalog.media_titles WHERE media_id = filled AND source = 'tmdb';
    INSERT INTO catalog.media_titles (media_id, language, title, source)
    SELECT filled, language, name, 'tmdb' FROM (VALUES ('pl', data->>'titlePl'), ('en', data->>'titleEn'),
        ('und', CASE WHEN data->>'titlePl' IS NULL AND data->>'titleEn' IS NULL THEN data->>'original' END)) n(language, name) WHERE name IS NOT NULL
    ON CONFLICT DO NOTHING;
    DELETE FROM catalog.media_details WHERE media_id = filled AND manual_fields = '{}';
    -- Gatunki muszą być w każdym wierszu, bo strona czyta jeden.
    INSERT INTO catalog.media_details AS d (media_id, language, overview, genres)
    SELECT filled, language, overview, data->'genres' FROM (VALUES ('pl', data->>'overviewPl'), ('en', data->>'overviewEn')) n(language, overview) WHERE overview IS NOT NULL OR language = 'en'
    ON CONFLICT (media_id, language) DO UPDATE SET overview = CASE WHEN 'overview' = ANY (d.manual_fields) THEN d.overview ELSE excluded.overview END,
        genres = CASE WHEN 'genres' = ANY (d.manual_fields) THEN d.genres ELSE excluded.genres END;
    SELECT catalog.complete_titles(ARRAY[filled]);
$$;

-- TO, CO JUŻ JEST

SELECT catalog.refresh_titles(ARRAY(SELECT media_id FROM catalog.media));
-- Bez statystyk świeżo wypełnionej tabeli pierwsze pytania po aktualizacji mogą wybrać wolny plan.
ANALYZE catalog.shown_titles;

-- Wersje z TMDB przyjdą ze zwykłym odświeżaniem, tylko wcześniej: średnio jeden tytuł na 20 sekund, a całość najwyżej w trzy dni.
-- Przy 640 tytułach to około trzech i pół godziny, a przy 30 000 siedem tytułów na minutę. Dane sprzed aktualizacji zostają widoczne.
UPDATE catalog.vod_checks SET complete = false, next_check_at = least(next_check_at, now() + interval '2 minutes'
    + random() * least(interval '3 days', interval '20 seconds' * (SELECT count(*) FROM catalog.vod_checks WHERE found)))
WHERE found AND checked_at IS NOT NULL;
