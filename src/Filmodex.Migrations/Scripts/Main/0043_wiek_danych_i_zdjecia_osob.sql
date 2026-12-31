-- Wiek danych z TMDB i TVDB, limit 6 miesięcy jako wybór administratora i małe zdjęcia osób.

-- Limit z regulaminu TMDB. Domyślnie wyłączony, także po aktualizacji.
ALTER TABLE catalog.vod_settings
    ADD COLUMN six_months    boolean NOT NULL DEFAULT false,
    -- Od kiedy limit działa. Przez pierwsze 30 dni stare opisy zostają widoczne, a portal odświeża je w tle.
    ADD COLUMN six_months_at timestamptz,
    -- Od kiedy TMDB jest wyłączone. Po 180 dniach dane znikają, niezależnie od limitu.
    ADD COLUMN disabled_at   timestamptz;
UPDATE catalog.vod_settings SET disabled_at = now() WHERE NOT enabled;

-- Dane z TMDB pobrane nie później niż wtedy trzeba usunąć. -infinity: niczego nie usuwamy z powodu wieku.
CREATE FUNCTION catalog.tmdb_since(pictures boolean DEFAULT false) RETURNS timestamptz LANGUAGE sql STABLE SECURITY DEFINER SET search_path = '' AS $$
    SELECT CASE WHEN NOT enabled AND disabled_at <= now() - interval '180 days' THEN now()
        -- Obrazów nie ma po co przetrzymywać, bo wracają przy użyciu. Sprzątanie usuwa je po trochu.
        WHEN six_months AND (pictures OR six_months_at <= now() - interval '30 days') THEN now() - interval '180 days'
        ELSE '-infinity' END
    FROM catalog.vod_settings
$$;
REVOKE EXECUTE ON FUNCTION catalog.tmdb_since(boolean) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.tmdb_since(boolean) TO filmodex_catalog, filmodex_search, filmodex_user_data, filmodex_availability;

-- Włączenie limitu przy starych danych niczego nie kasuje od razu. Tytuły dostają terminy rozłożone na 20 dni, a po 30 dniach znika to, czego nie udało się odświeżyć.
CREATE FUNCTION catalog.tmdb_limits_changed() RETURNS trigger LANGUAGE plpgsql SET search_path = '' AS $$
BEGIN
    IF NEW.enabled <> OLD.enabled THEN NEW.disabled_at := CASE WHEN NOT NEW.enabled THEN now() END; END IF;
    IF NEW.six_months <> OLD.six_months THEN
        NEW.six_months_at := CASE WHEN NEW.six_months THEN now() END;
        IF NEW.six_months THEN
            UPDATE catalog.vod_checks SET next_check_at = least(next_check_at, now() + random() * interval '20 days') WHERE checked_at <= now() - interval '150 days' AND attempts = 0;
            UPDATE catalog.film_collections SET next_check_at = least(next_check_at, now() + random() * interval '20 days') WHERE checked_at <= now() - interval '150 days' AND attempts = 0;
        END IF;
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER tmdb_limits_changed BEFORE UPDATE OF enabled, six_months ON catalog.vod_settings FOR EACH ROW EXECUTE FUNCTION catalog.tmdb_limits_changed();

-- Te widoki i funkcje miały wpisane 180 dni. Zmienia się w nich tylko to, więc bierzemy obecną treść zamiast powtarzać kilkaset linii.
-- catalog.source_ratings zostaje bez zmian, bo tam 180 dni dotyczy pliku z IMDb.
DO $$
DECLARE
    name text;
    body text;
BEGIN
    FOREACH name IN ARRAY ARRAY['vod_ready_logos', 'vod', 'ratings', 'tvdb', 'tmdb_titles', 'collection_titles', 'asked', 'asked_posters', 'collection_names'] LOOP
        body := pg_get_viewdef(('catalog.' || name)::regclass);
        IF position('(now() - ''180 days''::interval)' IN body) = 0 THEN RAISE 'Widok % nie ma limitu wieku', name; END IF;
        EXECUTE format('CREATE OR REPLACE VIEW catalog.%I AS %s', name, replace(body, '(now() - ''180 days''::interval)', '(SELECT catalog.tmdb_since())'));
    END LOOP;
    FOREACH name IN ARRAY ARRAY['add_requested(uuid)', 'add_parts(integer)', 'tmdb_switched()', 'tidy_titles()'] LOOP
        body := pg_get_functiondef(('catalog.' || name)::regprocedure);
        IF position('now() - interval ''180 days''' IN body) = 0 THEN RAISE 'Funkcja % nie ma limitu wieku', name; END IF;
        -- Plakaty znikają po trochu i wracają przy odświeżeniu tytułu.
        body := replace(body, 'WHERE from_tmdb AND poster_at <= now() - interval ''180 days'' AND NOT ''cover'' = ANY (manual_fields);',
            'WHERE media_id IN (SELECT m.media_id FROM catalog.media m WHERE m.from_tmdb AND m.poster_at <= catalog.tmdb_since(true) AND NOT ''cover'' = ANY (m.manual_fields) LIMIT 500);');
        IF name = 'tidy_titles()' AND position('LIMIT 500' IN body) = 0 THEN RAISE 'Nie ma zapytania o plakaty'; END IF;
        EXECUTE replace(body, 'now() - interval ''180 days''', 'catalog.tmdb_since()');
    END LOOP;
    -- Plakat, który portal już ma, nie wraca tylko dlatego, że minęły trzy miesiące.
    body := pg_get_functiondef('catalog.fill_title(uuid,jsonb)'::regprocedure);
    IF position('poster_at > now() - interval ''90 days''' IN body) = 0 THEN RAISE 'Nie ma warunku o plakacie'; END IF;
    EXECUTE replace(body, 'poster_at > now() - interval ''90 days''', 'cover_sha256 IS NOT NULL');
END $$;

CREATE OR REPLACE FUNCTION user_data.tidy_requests() RETURNS void LANGUAGE sql SECURITY DEFINER SET search_path = '' AS $$
    DELETE FROM user_data.requests WHERE state IN ('rejected', 'done') AND changed_at <= now() - interval '180 days';
    DELETE FROM user_data.notices WHERE created_at <= now() - interval '90 days';
    DELETE FROM user_data.notice_mails WHERE created_at <= now() - interval '90 days';
    DELETE FROM catalog.asked_titles a WHERE used_at <= now() - interval '1 day'
        AND NOT EXISTS (SELECT FROM user_data.requests r WHERE r.asked_id = a.asked_id)
        AND NOT EXISTS (SELECT FROM catalog.asked_titles o WHERE o.same_as = a.asked_id);
    UPDATE catalog.asked_titles SET poster = NULL, poster_at = NULL WHERE asked_id IN (SELECT asked_id FROM catalog.asked_titles WHERE poster_at <= catalog.tmdb_since(true) LIMIT 500);
    -- Nowe sezony sprawdzamy co tydzień. Reszta wraca z powodu wieku tylko wtedy, gdy działa limit.
    UPDATE catalog.asked_titles a SET wanted_at = now(), attempts = 0, next_try_at = now()
    WHERE wanted_at IS NULL AND next_try_at <= now() AND (SELECT enabled AND NOT paused FROM catalog.vod_settings)
        AND EXISTS (SELECT FROM user_data.requests r JOIN catalog.asked_titles o ON o.asked_id = r.asked_id
            WHERE coalesce(o.same_as, o.asked_id) = a.asked_id AND r.state IN ('new', 'accepted')
                AND (a.checked_at IS NULL OR a.checked_at <= now() - CASE WHEN r.seasons <> '{}' THEN interval '7 days'
                    WHEN (SELECT six_months FROM catalog.vod_settings) THEN interval '150 days' END));
$$;

-- Logo ma w TMDB nową nazwę pliku po każdej zmianie, więc raz pobrane nie wymaga odświeżania.
UPDATE catalog.vod_logos SET next_fetch_at = 'infinity' WHERE data IS NOT NULL;

-- Wiek danych. Jeden wiersz, zmienia go główny administrator.
CREATE TABLE catalog.data_age (
    only_row  boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    -- Do tylu godzin dane są nowe i portal nie pyta o nie ponownie.
    new_hours integer NOT NULL DEFAULT 24 CHECK (new_hours BETWEEN 1 AND 72),
    -- Po tylu dniach otwarcie strony tytułu ustawia go w kolejce.
    open_days integer NOT NULL DEFAULT 7 CHECK (open_days BETWEEN 3 AND 60),
    -- Po tylu dniach portal sam odświeża tytuł w tle.
    old_days  integer NOT NULL DEFAULT 30 CHECK (old_days BETWEEN 14 AND 90),
    CHECK (open_days <= old_days)
);
INSERT INTO catalog.data_age DEFAULT VALUES;
GRANT SELECT, UPDATE ON catalog.data_age TO filmodex_catalog;

-- Czy odpowiedź ma wszystko, o co pyta ta wersja portalu. Migracja, która potrzebuje nowych danych, ustawia false.
ALTER TABLE catalog.vod_checks ADD COLUMN complete boolean NOT NULL DEFAULT false;
UPDATE catalog.vod_checks c SET complete = true WHERE premieres_at IS NOT NULL AND EXISTS (SELECT FROM catalog.releases r WHERE r.media_id = c.media_id);

-- Zwykły tytuł czeka, aż dane będą stare. Częściej pytamy tylko o śledzone i o znalezione premiery, bo ich daty się przesuwają.
CREATE OR REPLACE FUNCTION catalog.check_every(title uuid) RETURNS interval LANGUAGE sql STABLE SECURITY DEFINER SET search_path = '' AS $$
    SELECT coalesce(CASE
        WHEN catalog.is_tracked(title) AND CASE m.type WHEN 'series' THEN m.series_status IS DISTINCT FROM 'ended'
            ELSE NOT EXISTS (SELECT FROM catalog.premieres p WHERE p.media_id = title AND (p.kind = 'digital' AND p.day < current_date - 7 OR p.day < current_date - 365)) END THEN interval '2 days'
        WHEN m.added_by = 'premiere' AND NOT catalog.is_used(title) THEN (SELECT CASE WHEN min(p.day) <= current_date + 31 THEN interval '2 days' WHEN min(p.day) IS NOT NULL THEN interval '7 days' END
            FROM catalog.premieres p WHERE p.media_id = title AND p.day >= current_date) END, a.old)
    FROM catalog.media m CROSS JOIN (SELECT make_interval(days => old_days) AS old FROM catalog.data_age) a WHERE m.media_id = title
$$;

-- Terminy zwykłych tytułów po zmianie ustawień i po tej aktualizacji. Rozkłada je na trzecią część okresu, żeby nie wróciły jako fala.
-- Tytuł z niepełnymi danymi albo po nieudanej próbie zachowuje swój termin.
CREATE FUNCTION catalog.plan_checks() RETURNS void LANGUAGE sql SECURITY DEFINER SET search_path = '' AS $$
    UPDATE catalog.vod_checks c SET next_check_at = greatest(now(), c.checked_at + a.old) + random() * a.old / 3
    FROM (SELECT make_interval(days => old_days) AS old FROM catalog.data_age) a
    WHERE c.checked_at IS NOT NULL AND c.attempts = 0 AND c.complete AND catalog.check_every(c.media_id) = a.old;
    UPDATE catalog.tvdb_checks c SET next_check_at = greatest(now(), c.checked_at + a.old) + random() * a.old / 3
    FROM (SELECT make_interval(days => old_days) AS old FROM catalog.data_age) a
    WHERE c.checked_at IS NOT NULL AND c.attempts = 0 AND c.dates_known AND c.next_check_at < 'infinity' AND NOT catalog.is_tracked(c.media_id);
$$;
REVOKE EXECUTE ON FUNCTION catalog.plan_checks() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.plan_checks() TO filmodex_catalog;
SELECT catalog.plan_checks();

-- Wiek danych każdego tytułu w każdej usłudze. is_new: nie pytamy ponownie, nawet na prośbę. on_open: otwarcie strony ustawia tytuł w kolejce.
-- Po nieudanej próbie, zmianie numeru albo kraju i przy niepełnych danych nic nie jest nowe.
CREATE VIEW catalog.data_ages AS
SELECT t.service, t.media_id, t.checked_at,
    t.ready AND t.checked_at > now() - make_interval(hours => a.new_hours) AS is_new,
    t.may_ask AND t.checked_at <= now() - make_interval(days => CASE WHEN t.is_over THEN a.old_days ELSE a.open_days END) AS on_open
FROM (
    SELECT 'tmdb' AS service, v.media_id, v.checked_at, v.error IS NULL AND c.attempts = 0 AND c.complete AS ready, c.attempts = 0 OR c.next_check_at <= now() AS may_ask, false AS is_over
    FROM catalog.vod v JOIN catalog.vod_checks c USING (media_id) WHERE v.lookup IS NOT NULL AND v.checked_at IS NOT NULL
    UNION ALL
    -- Zakończony serial już się nie zmienia, więc czeka dłużej.
    SELECT 'tvdb', v.media_id, v.checked_at, v.error IS NULL AND c.attempts = 0 AND c.dates_known, c.attempts = 0 OR c.next_check_at <= now(), c.next_check_at = 'infinity'
    FROM catalog.tvdb v JOIN catalog.tvdb_checks c USING (media_id) WHERE v.lookup IS NOT NULL AND v.checked_at IS NOT NULL
) t CROSS JOIN catalog.data_age a;
GRANT SELECT ON catalog.data_ages TO filmodex_catalog;

-- Płeć z pola gender w TMDB: 1 kobieta, 2 mężczyzna. Służy tylko do wyboru rysunku, gdy nie ma zdjęcia. NULL: TMDB nie podaje albo portal jeszcze nie wie.
ALTER TABLE catalog.persons ADD COLUMN gender smallint CHECK (gender IN (1, 2));

-- Małe zdjęcia przy nazwiskach. Wiersz powstaje dopiero, gdy ktoś otworzy tytuł z tą osobą.
CREATE TABLE catalog.person_faces (
    person_id    integer PRIMARY KEY REFERENCES catalog.persons ON DELETE CASCADE,
    face         bytea,
    face_path    text NOT NULL,
    face_at      timestamptz,
    face_next_at timestamptz DEFAULT now(),
    face_tries   integer NOT NULL DEFAULT 0,
    -- Kiedy ktoś ostatnio zamówił to zdjęcie.
    asked_at     timestamptz NOT NULL DEFAULT now(),
    CHECK ((face IS NULL) = (face_at IS NULL))
);
ALTER TABLE catalog.person_faces ALTER COLUMN face SET STORAGE EXTERNAL;
CREATE INDEX person_faces_next ON catalog.person_faces (face_next_at) WHERE face_next_at IS NOT NULL;
GRANT SELECT, INSERT, UPDATE, DELETE ON catalog.person_faces TO filmodex_catalog;

-- Pliki, które moderator oznaczył jako błędne. Ten sam plik nie wróci, dopóki ktoś nie cofnie oznaczenia.
CREATE TABLE catalog.wrong_photos (
    person_id integer NOT NULL REFERENCES catalog.persons ON DELETE CASCADE,
    path      text NOT NULL,
    marked_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (person_id, path)
);
GRANT SELECT, INSERT, DELETE ON catalog.wrong_photos TO filmodex_catalog;

CREATE OR REPLACE VIEW catalog.person_photos AS
SELECT d.person_id, d.photo AS data FROM catalog.person_details d
WHERE d.photo_at > (SELECT catalog.tmdb_since()) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1)
    AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = d.person_id AND w.path = d.photo_path);

CREATE VIEW catalog.faces AS
SELECT f.person_id, f.face AS data, f.face_at, f.face_next_at IS NOT NULL AND NOT (SELECT paused FROM catalog.vod_settings LIMIT 1) AS waiting FROM catalog.person_faces f
WHERE (SELECT enabled FROM catalog.vod_settings LIMIT 1) AND (f.face_at IS NULL OR f.face_at > (SELECT catalog.tmdb_since()))
    AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = f.person_id AND w.path = f.face_path);
GRANT SELECT ON catalog.faces TO filmodex_search, filmodex_catalog;

CREATE OR REPLACE VIEW catalog.people AS
SELECT p.person_id, p.name, p.department, p.profile_path IS NOT NULL AS has_photo,
    (d.wanted_at IS NOT NULL OR d.photo_next_at IS NOT NULL) AND NOT (SELECT paused FROM catalog.vod_settings LIMIT 1) AS waiting,
    d.checked_at, d.birthday, d.deathday, d.birthplace, b.text_pl AS biography_pl, b.text_en AS biography_en, b.fetched_at AS biography_at, d.photo_at, p.search_name,
    p.gender,
    -- Moderator może cofnąć oznaczenie, dopóki portal nie dostał innego pliku.
    d.photo_at IS NULL AND EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = p.person_id) AS photo_is_wrong
FROM catalog.persons p
LEFT JOIN (
    SELECT x.person_id, x.wanted_at, x.photo_next_at, fresh.checked_at, fresh.birthday, fresh.deathday, fresh.birthplace, shown.photo_at
    FROM catalog.person_details x
    LEFT JOIN LATERAL (SELECT x.checked_at, x.birthday, x.deathday, x.birthplace WHERE x.checked_at > (SELECT catalog.tmdb_since())) fresh ON true
    LEFT JOIN LATERAL (SELECT x.photo_at WHERE x.photo_at > (SELECT catalog.tmdb_since())
        AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = x.person_id AND w.path = x.photo_path)) shown ON true
) d USING (person_id)
LEFT JOIN catalog.person_biographies b ON b.person_id = p.person_id AND b.fetched_at > now() - interval '1 day'
WHERE (SELECT enabled FROM catalog.vod_settings LIMIT 1);

CREATE OR REPLACE VIEW catalog.credits AS
SELECT t.media_id, t.person_id, p.name, t.role, t.position, t.character, p.gender, f.face_at,
    -- Czy warto zamówić zdjęcie: TMDB jakieś zna, portal go nie ma i nikt nie oznaczył go jako błędne.
    f.face_at IS NULL AND p.profile_path IS NOT NULL AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = p.person_id AND w.path = p.profile_path) AS may_ask
FROM catalog.title_credits t JOIN catalog.persons p USING (person_id) JOIN catalog.tmdb_titles v USING (media_id)
LEFT JOIN catalog.faces f ON f.person_id = t.person_id;
