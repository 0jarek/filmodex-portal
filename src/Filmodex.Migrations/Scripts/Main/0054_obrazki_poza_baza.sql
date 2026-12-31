-- OBRAZKI POZA BAZĄ
-- Plik leży w magazynie (folder albo S3) pod skrótem treści. W bazie jest jego wpis i to, kto na niego wskazuje.
-- Zapisuje, czyta i usuwa je tylko Filmodex.Pictures. Dotychczasowe obrazki portal przenosi w tle, a do tego czasu czyta je z kolumn old_image.

CREATE TABLE catalog.pictures (
    sha256       text PRIMARY KEY CHECK (sha256 ~ '^[0-9a-f]{64}$' AND sha256 !~ '\n'),
    type         text NOT NULL,
    bytes        bigint NOT NULL,
    -- Ostatni zapis. Świeżego wpisu sprzątanie nie rusza, bo ktoś zaraz na niego wskaże.
    saved_at     timestamptz NOT NULL DEFAULT now(),
    -- Kiedy plik na pewno trafił do magazynu. NULL: jeszcze nie albo zginął.
    stored_at    timestamptz,
    -- Od kiedy nic go nie używa. Plik znika dobę później, więc trwająca kopia zdąży go zabrać.
    unused_since timestamptz
);
CREATE INDEX pictures_unused ON catalog.pictures (unused_since) WHERE unused_since IS NOT NULL;

CREATE TABLE catalog.picture_state (
    only_row    boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    -- Kiedy skończyło się przenoszenie z bazy i kiedy baza oddała miejsce po obrazkach.
    moved_at    timestamptz,
    shrunk_at   timestamptz,
    -- Kiedy portal ostatnio porównał magazyn z wpisami.
    compared_at timestamptz,
    -- Przenosi i porównuje jedna replika naraz.
    busy_until  timestamptz NOT NULL DEFAULT '-infinity',
    busy_by     uuid
);
INSERT INTO catalog.picture_state DEFAULT VALUES;

-- Ten numer jest też w magazynie. Dzięki niemu portal nie zapisze obrazków w cudzym ani w odłączonym miejscu.
CREATE FUNCTION catalog.install_id() RETURNS uuid
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$ SELECT install_id FROM backup.settings $$;

-- Nowy obrazek w miejscu starego: nieprzeniesione bajty poprzedniego są już zbędne.
CREATE FUNCTION catalog.drop_old_image() RETURNS trigger LANGUAGE plpgsql SET search_path = ''
AS $$ BEGIN NEW.old_image := NULL; RETURN NEW; END $$;

DROP VIEW catalog.credits, catalog.person_photos, catalog.faces, catalog.asked_posters, catalog.vod_ready_logos;

ALTER TABLE catalog.covers RENAME COLUMN data TO old_image;
ALTER TABLE catalog.covers ADD COLUMN picture text;
UPDATE catalog.covers SET picture = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE catalog.person_details RENAME COLUMN photo TO old_image;
ALTER TABLE catalog.person_details DROP CONSTRAINT person_details_check, ADD COLUMN photo text;
UPDATE catalog.person_details SET photo = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE catalog.person_faces RENAME COLUMN face TO old_image;
ALTER TABLE catalog.person_faces DROP CONSTRAINT person_faces_check, ADD COLUMN face text;
UPDATE catalog.person_faces SET face = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE catalog.vod_logos RENAME COLUMN data TO old_image;
ALTER TABLE catalog.vod_logos DROP CONSTRAINT vod_logos_check, ADD COLUMN picture text;
UPDATE catalog.vod_logos SET picture = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE catalog.asked_titles RENAME COLUMN poster TO old_image;
ALTER TABLE catalog.asked_titles DROP CONSTRAINT asked_titles_check1, ADD COLUMN poster text;
UPDATE catalog.asked_titles SET poster = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE catalog.rating_signs RENAME COLUMN image TO old_image;
ALTER TABLE catalog.rating_signs DROP CONSTRAINT rating_signs_image_check, ALTER COLUMN old_image DROP NOT NULL, ADD COLUMN image text;
UPDATE catalog.rating_signs SET image = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE user_data.avatars RENAME COLUMN image TO old_image;
ALTER TABLE user_data.avatars DROP CONSTRAINT avatars_check, DROP CONSTRAINT avatars_image_check, ADD COLUMN image text;
UPDATE user_data.avatars SET image = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;
ALTER TABLE availability.server_icons RENAME COLUMN image TO old_image;
ALTER TABLE availability.server_icons DROP CONSTRAINT server_icons_check, DROP CONSTRAINT server_icons_image_check, ADD COLUMN image text;
UPDATE availability.server_icons SET image = encode(sha256(old_image), 'hex') WHERE old_image IS NOT NULL;

INSERT INTO catalog.pictures (sha256, type, bytes)
SELECT picture, 'image/webp', max(octet_length(old_image)) FROM (
    SELECT picture AS picture, old_image FROM catalog.covers
    UNION ALL SELECT photo AS picture, old_image FROM catalog.person_details
    UNION ALL SELECT face AS picture, old_image FROM catalog.person_faces
    UNION ALL SELECT picture AS picture, old_image FROM catalog.vod_logos
    UNION ALL SELECT poster AS picture, old_image FROM catalog.asked_titles
    UNION ALL SELECT image AS picture, old_image FROM catalog.rating_signs
    UNION ALL SELECT image AS picture, old_image FROM user_data.avatars
    UNION ALL SELECT image AS picture, old_image FROM availability.server_icons
) old WHERE old_image IS NOT NULL GROUP BY picture;
UPDATE catalog.picture_state SET moved_at = now(), shrunk_at = now() WHERE NOT EXISTS (SELECT FROM catalog.pictures);

ALTER TABLE catalog.covers ADD FOREIGN KEY (picture) REFERENCES catalog.pictures;
ALTER TABLE catalog.person_details ADD FOREIGN KEY (photo) REFERENCES catalog.pictures, ADD CONSTRAINT person_details_check CHECK ((photo IS NULL) = (photo_at IS NULL));
ALTER TABLE catalog.person_faces ADD FOREIGN KEY (face) REFERENCES catalog.pictures, ADD CONSTRAINT person_faces_check CHECK ((face IS NULL) = (face_at IS NULL));
ALTER TABLE catalog.vod_logos ADD FOREIGN KEY (picture) REFERENCES catalog.pictures, ADD CONSTRAINT vod_logos_check CHECK ((picture IS NULL) = (fetched_at IS NULL));
ALTER TABLE catalog.asked_titles ADD FOREIGN KEY (poster) REFERENCES catalog.pictures, ADD CONSTRAINT asked_titles_check1 CHECK ((poster IS NULL) = (poster_at IS NULL));
ALTER TABLE catalog.rating_signs ADD FOREIGN KEY (image) REFERENCES catalog.pictures;
ALTER TABLE user_data.avatars ADD FOREIGN KEY (image) REFERENCES catalog.pictures, ADD CONSTRAINT avatars_check CHECK ((kind = 'ready') = (ready IS NOT NULL) AND (kind = 'ready') = (image IS NULL));
ALTER TABLE availability.server_icons ADD FOREIGN KEY (image) REFERENCES catalog.pictures, ADD CONSTRAINT server_icons_check CHECK ((icon IS NULL) = (color IS NULL) AND (icon IS NULL OR image IS NULL));
CREATE TRIGGER old_image BEFORE UPDATE OF picture ON catalog.covers FOR EACH ROW WHEN (NEW.picture IS DISTINCT FROM OLD.picture) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF photo ON catalog.person_details FOR EACH ROW WHEN (NEW.photo IS DISTINCT FROM OLD.photo) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF face ON catalog.person_faces FOR EACH ROW WHEN (NEW.face IS DISTINCT FROM OLD.face) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF picture ON catalog.vod_logos FOR EACH ROW WHEN (NEW.picture IS DISTINCT FROM OLD.picture) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF poster ON catalog.asked_titles FOR EACH ROW WHEN (NEW.poster IS DISTINCT FROM OLD.poster) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF image ON catalog.rating_signs FOR EACH ROW WHEN (NEW.image IS DISTINCT FROM OLD.image) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF image ON user_data.avatars FOR EACH ROW WHEN (NEW.image IS DISTINCT FROM OLD.image) EXECUTE FUNCTION catalog.drop_old_image();
CREATE TRIGGER old_image BEFORE UPDATE OF image ON availability.server_icons FOR EACH ROW WHEN (NEW.image IS DISTINCT FROM OLD.image) EXECUTE FUNCTION catalog.drop_old_image();

-- Usunięcie wpisu sprawdza, czy nic na niego nie wskazuje.
CREATE INDEX covers_picture ON catalog.covers (picture);
CREATE INDEX person_details_photo_sha ON catalog.person_details (photo) WHERE photo IS NOT NULL;
CREATE INDEX person_faces_face ON catalog.person_faces (face) WHERE face IS NOT NULL;

-- PRZENOSZENIE Z BAZY

-- Do tylu nieprzeniesionych obrazków. Ten sam może wrócić dwa razy.
CREATE FUNCTION catalog.old_pictures(most integer) RETURNS TABLE (sha256 text, data bytea)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT picture, old_image FROM catalog.covers WHERE old_image IS NOT NULL
    UNION ALL SELECT photo, old_image FROM catalog.person_details WHERE old_image IS NOT NULL
    UNION ALL SELECT face, old_image FROM catalog.person_faces WHERE old_image IS NOT NULL
    UNION ALL SELECT picture, old_image FROM catalog.vod_logos WHERE old_image IS NOT NULL
    UNION ALL SELECT poster, old_image FROM catalog.asked_titles WHERE old_image IS NOT NULL
    UNION ALL SELECT image, old_image FROM catalog.rating_signs WHERE old_image IS NOT NULL
    UNION ALL SELECT image, old_image FROM user_data.avatars WHERE old_image IS NOT NULL
    UNION ALL SELECT image, old_image FROM availability.server_icons WHERE old_image IS NOT NULL
    LIMIT most
$$;

CREATE FUNCTION catalog.old_picture(wanted text) RETURNS bytea
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT old_image FROM catalog.covers WHERE picture = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM catalog.person_details WHERE photo = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM catalog.person_faces WHERE face = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM catalog.vod_logos WHERE picture = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM catalog.asked_titles WHERE poster = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM catalog.rating_signs WHERE image = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM user_data.avatars WHERE image = wanted AND old_image IS NOT NULL
    UNION ALL SELECT old_image FROM availability.server_icons WHERE image = wanted AND old_image IS NOT NULL
    LIMIT 1
$$;

-- Te pliki są już w magazynie, a ich skróty się zgadzają.
CREATE FUNCTION catalog.forget_old_pictures(moved text[]) RETURNS void
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE catalog.pictures SET stored_at = now() WHERE sha256 = ANY (moved);
    UPDATE catalog.covers SET old_image = NULL WHERE picture = ANY (moved) AND old_image IS NOT NULL;
    UPDATE catalog.person_details SET old_image = NULL WHERE photo = ANY (moved) AND old_image IS NOT NULL;
    UPDATE catalog.person_faces SET old_image = NULL WHERE face = ANY (moved) AND old_image IS NOT NULL;
    UPDATE catalog.vod_logos SET old_image = NULL WHERE picture = ANY (moved) AND old_image IS NOT NULL;
    UPDATE catalog.asked_titles SET old_image = NULL WHERE poster = ANY (moved) AND old_image IS NOT NULL;
    UPDATE catalog.rating_signs SET old_image = NULL WHERE image = ANY (moved) AND old_image IS NOT NULL;
    UPDATE user_data.avatars SET old_image = NULL WHERE image = ANY (moved) AND old_image IS NOT NULL;
    UPDATE availability.server_icons SET old_image = NULL WHERE image = ANY (moved) AND old_image IS NOT NULL;
$$;

-- SPRZĄTANIE

CREATE FUNCTION catalog.mark_unused_pictures() RETURNS void
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    WITH used AS MATERIALIZED (
        SELECT picture AS picture FROM catalog.covers WHERE picture IS NOT NULL
        UNION ALL SELECT photo AS picture FROM catalog.person_details WHERE photo IS NOT NULL
        UNION ALL SELECT face AS picture FROM catalog.person_faces WHERE face IS NOT NULL
        UNION ALL SELECT picture AS picture FROM catalog.vod_logos WHERE picture IS NOT NULL
        UNION ALL SELECT poster AS picture FROM catalog.asked_titles WHERE poster IS NOT NULL
        UNION ALL SELECT image AS picture FROM catalog.rating_signs WHERE image IS NOT NULL
        UNION ALL SELECT image AS picture FROM user_data.avatars WHERE image IS NOT NULL
        UNION ALL SELECT image AS picture FROM availability.server_icons WHERE image IS NOT NULL
    ), again AS (
        UPDATE catalog.pictures SET unused_since = NULL WHERE unused_since IS NOT NULL AND sha256 IN (SELECT picture FROM used)
    )
    -- Godzina zapasu na zapis, który dopiero trwa.
    UPDATE catalog.pictures SET unused_since = now() WHERE unused_since IS NULL AND saved_at < now() - interval '1 hour' AND sha256 NOT IN (SELECT picture FROM used)
$$;

-- Porównanie z tym, co naprawdę jest w magazynie. Nieznane pliki, na przykład po odtworzeniu starszej kopii, dostają wpis i znikają zwykłą drogą.
-- Zwraca wpisy, których plików brakuje albo mają inną wielkość. Pomija zapisane już po zrobieniu listy.
CREATE FUNCTION catalog.compare_pictures(names text[], sizes bigint[], listed_at timestamptz) RETURNS TABLE (sha256 text)
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    INSERT INTO catalog.pictures (sha256, type, bytes, stored_at) SELECT name, 'image/webp', size, now() FROM unnest(names, sizes) f(name, size) ON CONFLICT DO NOTHING;
    -- Plik zapisany, a wpis nie, bo proces przerwano w połowie.
    UPDATE catalog.pictures p SET stored_at = now() FROM unnest(names, sizes) f(name, size) WHERE p.sha256 = f.name AND p.bytes = f.size AND p.stored_at IS NULL;
    SELECT p.sha256 FROM catalog.pictures p LEFT JOIN unnest(names, sizes) f(name, size) ON f.name = p.sha256
    WHERE p.stored_at < listed_at AND p.saved_at < listed_at AND f.size IS DISTINCT FROM p.bytes
$$;

-- Tych plików na pewno nie ma. Co portal potrafi pobrać jeszcze raz, wraca zwykłą drogą: okładki przysyła plugin, plakaty i logotypy worker,
-- a zdjęcia osób po otwarciu strony. Avatara, ikony serwera i obrazka źródła ocen nie da się pobrać, więc widać wtedy domyślne.
CREATE FUNCTION catalog.lose_pictures(lost text[]) RETURNS void
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE catalog.pictures SET stored_at = NULL WHERE sha256 = ANY (lost);
    UPDATE catalog.media SET poster_next_at = now(), poster_tries = 0
    WHERE from_tmdb AND poster_path IS NOT NULL AND cover_instance_id IS NULL AND cover_sha256 IN (SELECT c.sha256 FROM catalog.covers c WHERE c.picture = ANY (lost));
    DELETE FROM catalog.covers WHERE picture = ANY (lost);
    UPDATE catalog.person_details SET photo = NULL, photo_at = NULL WHERE photo = ANY (lost);
    DELETE FROM catalog.person_faces WHERE face = ANY (lost);
    UPDATE catalog.vod_logos SET picture = NULL, fetched_at = NULL, next_fetch_at = now(), attempts = 0 WHERE picture = ANY (lost);
    UPDATE catalog.asked_titles SET poster = NULL, poster_at = NULL, poster_next_at = now(), poster_tries = 0 WHERE poster = ANY (lost);
$$;

REVOKE EXECUTE ON FUNCTION catalog.install_id(), catalog.drop_old_image(), catalog.old_pictures(integer), catalog.old_picture(text), catalog.forget_old_pictures(text[]),
    catalog.mark_unused_pictures(), catalog.compare_pictures(text[], bigint[], timestamptz), catalog.lose_pictures(text[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.install_id(), catalog.old_pictures(integer), catalog.old_picture(text), catalog.forget_old_pictures(text[]),
    catalog.mark_unused_pictures(), catalog.compare_pictures(text[], bigint[], timestamptz), catalog.lose_pictures(text[]) TO filmodex_catalog;
-- Bez przepisania tabel baza nie oddałaby miejsca po obrazkach.
GRANT MAINTAIN ON catalog.covers, catalog.person_details, catalog.person_faces, catalog.vod_logos, catalog.asked_titles TO filmodex_catalog;

-- WIDOKI I FUNKCJE, KTÓRE ZWRACAŁY OBRAZEK, ZWRACAJĄ JEGO SKRÓT

CREATE VIEW catalog.person_photos AS
SELECT d.person_id, d.photo AS picture FROM catalog.person_details d
WHERE d.photo_at > (SELECT catalog.tmdb_since()) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1)
    AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = d.person_id AND w.path = d.photo_path);

CREATE VIEW catalog.faces AS
SELECT f.person_id, f.face AS picture, f.face_at, f.face_next_at IS NOT NULL AND NOT (SELECT paused FROM catalog.vod_settings LIMIT 1) AS waiting
FROM catalog.person_faces f
WHERE (SELECT enabled FROM catalog.vod_settings LIMIT 1) AND (f.face_at IS NULL OR f.face_at > (SELECT catalog.tmdb_since()))
    AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = f.person_id AND w.path = f.face_path);

CREATE VIEW catalog.asked_posters AS
SELECT asked_id, poster AS picture FROM catalog.asked_titles
WHERE poster_at > (SELECT catalog.tmdb_since()) AND (SELECT enabled FROM catalog.vod_settings LIMIT 1);

CREATE VIEW catalog.vod_ready_logos AS
SELECT path, picture FROM catalog.vod_logos WHERE picture IS NOT NULL AND fetched_at > (SELECT catalog.tmdb_since());

-- Bez zmian. Trzeba go było usunąć, bo korzysta z catalog.faces.
CREATE VIEW catalog.credits AS
SELECT t.media_id, t.person_id, p.name, t.role, t.position, t.character, p.gender, f.face_at,
    -- Czy warto zamówić zdjęcie: TMDB jakieś zna, portal go nie ma i nikt nie oznaczył go jako błędne.
    f.face_at IS NULL AND p.profile_path IS NOT NULL AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = p.person_id AND w.path = p.profile_path) AS may_ask
FROM catalog.title_credits t JOIN catalog.persons p USING (person_id) JOIN catalog.tmdb_titles v USING (media_id)
LEFT JOIN catalog.faces f ON f.person_id = t.person_id;

GRANT SELECT ON catalog.credits, catalog.person_photos, catalog.faces, catalog.asked_posters, catalog.vod_ready_logos TO filmodex_search;

-- Bez zmian poza nazwą kolumny.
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
        (SELECT c.sha256 FROM catalog.covers c WHERE c.sha256 = m.cover_sha256 AND c.picture IS NOT NULL) AS cover
    FROM catalog.external_ids e JOIN catalog.media m USING (media_id) JOIN catalog.shown_titles s USING (media_id)
    WHERE m.hidden_at IS NULL AND (t.type IS NULL OR e.type = t.type)
        AND (e.provider = 'tmdb' AND e.value = t.tmdb_id::text OR e.provider = 'imdb' AND e.value = coalesce(t.imdb_id, a.imdb_id))
    ORDER BY e.provider = 'tmdb' DESC LIMIT 1
) m ON true;

CREATE OR REPLACE FUNCTION user_data.list_faces(wanted uuid[], viewer uuid)
RETURNS TABLE(list_id uuid, titles integer, saves integer, covers text[])
LANGUAGE sql
STABLE SECURITY DEFINER
SET search_path TO ''
AS $$
    SELECT l.list_id,
        (SELECT count(*)::integer FROM user_data.list_titles t JOIN catalog.media m USING (media_id) WHERE t.list_id = l.list_id AND (l.user_id = viewer OR m.hidden_at IS NULL)),
        (SELECT count(*)::integer FROM user_data.list_saves s WHERE s.list_id = l.list_id),
        ARRAY(SELECT '/api/covers/' || m.cover_sha256 FROM user_data.list_titles t JOIN catalog.media m USING (media_id) JOIN catalog.covers c ON c.sha256 = m.cover_sha256 AND c.picture IS NOT NULL
            WHERE t.list_id = l.list_id AND m.hidden_at IS NULL ORDER BY t.place, t.media_id LIMIT 4)
    FROM user_data.lists l WHERE l.list_id = ANY (wanted)
$$;

CREATE OR REPLACE FUNCTION user_data.newsletter_news(chosen uuid[], since timestamp with time zone, until timestamp with time zone, places uuid[], show_max integer)
RETURNS TABLE(media_id uuid, type text, title_pl text, title_en text, year integer, servers text[], episodes integer, seasons integer[], cover text, arrived_at timestamp with time zone, total integer)
LANGUAGE sql
STABLE SECURITY DEFINER
SET search_path TO ''
SET jit TO 'off'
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
        (SELECT c.sha256 FROM catalog.covers c WHERE c.sha256 = l.cover_sha256 AND c.picture IS NOT NULL), l.arrived, l.total
    FROM listed l JOIN catalog.shown_titles s USING (media_id) WHERE l.place <= $5 ORDER BY l.place
$$;

CREATE OR REPLACE FUNCTION catalog.add_requested(asked uuid)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path TO ''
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
            INSERT INTO catalog.covers (sha256, picture) VALUES (t.poster, t.poster) ON CONFLICT DO NOTHING;
            UPDATE catalog.media SET cover_sha256 = t.poster, poster_path = t.poster_path, poster_at = t.poster_at WHERE media_id = title;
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

DROP FUNCTION catalog.save_avatar(uuid, bytea);
CREATE FUNCTION catalog.save_avatar(download uuid, picture text) RETURNS void
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    WITH done AS (DELETE FROM user_data.avatar_downloads WHERE download_id = download RETURNING user_id)
    INSERT INTO user_data.avatars (user_id, kind, image, google_at) SELECT user_id, 'google', picture, now() FROM done
    ON CONFLICT (user_id) DO UPDATE SET kind = 'google', ready = NULL, image = excluded.image, google_at = now(), changed_at = now()
$$;

DROP FUNCTION user_data.visible_avatars(uuid, uuid[]);
CREATE FUNCTION user_data.visible_avatars(viewer uuid, people uuid[]) RETURNS TABLE (user_id uuid, ready text, image text)
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT a.user_id, a.ready, a.image FROM user_data.avatars a LEFT JOIN user_data.preferences p USING (user_id)
    WHERE a.user_id = ANY (people) AND (a.user_id = viewer OR CASE p.avatar_visibility
        WHEN 'everyone' THEN NOT user_data.apart(viewer, a.user_id)
        WHEN 'friends' THEN a.user_id IN (SELECT user_data.circle(viewer))
        ELSE false END)
$$;

DROP FUNCTION availability.visible_server_icons(uuid, uuid[]);
CREATE FUNCTION availability.visible_server_icons(viewer uuid, managed uuid[])
RETURNS TABLE (instance_id uuid, name text, icon text, color text, image text, own boolean)
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT i.instance_id, i.name, coalesce(s.icon, s.default_icon), coalesce(s.color, s.default_color), s.image, s.icon IS NOT NULL OR s.image IS NOT NULL
    FROM availability.instances i JOIN availability.server_icons s USING (instance_id)
    WHERE managed IS NULL OR i.instance_id = ANY (managed)
       OR (i.is_active AND i.access_mode = 'assigned' AND EXISTS (SELECT FROM availability.user_assignments a WHERE a.instance_id = i.instance_id AND a.user_id = viewer))
$$;

REVOKE EXECUTE ON FUNCTION catalog.save_avatar(uuid, text), user_data.visible_avatars(uuid, uuid[]), availability.visible_server_icons(uuid, uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.save_avatar(uuid, text) TO filmodex_catalog;
GRANT EXECUTE ON FUNCTION user_data.visible_avatars(uuid, uuid[]) TO filmodex_user_data;
GRANT EXECUTE ON FUNCTION availability.visible_server_icons(uuid, uuid[]) TO filmodex_availability;

-- KOPIE

ALTER TABLE backup.runs
    -- Ile obrazków obejmuje kopia i ilu nie dało się zabrać. NULL: kopia sprzed tej zmiany, z obrazkami w środku bazy.
    ADD COLUMN pictures integer,
    ADD COLUMN pictures_missing integer;
ALTER TABLE backup.folder DROP CONSTRAINT folder_status_check,
    ADD CONSTRAINT folder_status_check CHECK (status IN ('ok', 'unconfirmed', 'missing', 'changed', 'readonly', 'stalled'));
