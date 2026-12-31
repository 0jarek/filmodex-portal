-- KATALOG

ALTER TABLE catalog.media
    -- Rok ostatniego odcinka. Przy trwającym serialu nie oznacza końca.
    ADD COLUMN end_year integer,
    ADD COLUMN series_status text CHECK (series_status IN ('continuing', 'ended', 'unreleased'));

-- DOSTĘPNOŚĆ

-- movie i episode to pliki, a series to wpis serialu bez pliku. Sezony wynikają z numerów odcinków.
ALTER TABLE availability.copies
    ADD COLUMN type text NOT NULL DEFAULT 'movie' CHECK (type IN ('movie', 'series', 'episode')),
    -- dvd lub absolute: numery odcinków z tego serwera mogą nie pasować do innych.
    ADD COLUMN display_order text,
    ADD COLUMN series_copy_id text,
    ADD COLUMN season_number integer,
    ADD COLUMN episode_number integer,
    ADD COLUMN episode_number_end integer,
    ADD COLUMN air_date date,
    -- Plugin nie wysyła tytułów odcinków z nazwy pliku, więc w odróżnieniu od source_title wolno go pokazać.
    ADD COLUMN episode_title text,
    ADD COLUMN runtime_minutes integer,
    ADD CONSTRAINT copies_series CHECK ((type = 'episode') = (series_copy_id IS NOT NULL)),
    DROP CONSTRAINT copies_complete,
    ADD CONSTRAINT copies_complete CHECK (removed_at IS NOT NULL OR (
        library_id IS NOT NULL AND (type = 'episode' OR source_title IS NOT NULL) AND (media_id IS NULL) = (pending_reason IS NOT NULL))),
    DROP CONSTRAINT copies_pending_reason_check,
    -- no_series: odcinek czeka, aż serwer przyśle jego serial.
    ADD CONSTRAINT copies_pending_reason_check CHECK (pending_reason IN ('missing_id', 'conflict', 'new_film', 'ignored', 'no_series'));
CREATE INDEX copies_series_copy_id ON availability.copies (instance_id, series_copy_id) WHERE series_copy_id IS NOT NULL;

-- Ten sam numer w TMDB może oznaczać film i serial, więc klucze są osobne. Odcinek nie ma klucza, bo nie podlega decyzjom.
-- Klucze filmów się nie zmieniają, więc dotychczasowe decyzje obowiązują.
CREATE FUNCTION availability.match_key(type text, title text, year integer, imdb text, tmdb text, tvdb text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE type WHEN 'movie' THEN '' WHEN 'series' THEN 'series:' END
    || CASE WHEN coalesce(imdb, tmdb, tvdb) IS NULL THEN 'title:' || coalesce(year::text, '') || ':' || lower(title)
            ELSE 'id:' || coalesce(imdb, '') || ':' || coalesce(tmdb, '') || ':' || coalesce(tvdb, '') END;
GRANT EXECUTE ON FUNCTION availability.match_key(text, text, integer, text, text, text) TO filmodex_availability;
ALTER TABLE availability.copies ALTER COLUMN match_key SET EXPRESSION AS (
    availability.match_key(type, source_title, source_year, source_imdb, source_tmdb, source_tvdb));
DROP FUNCTION availability.match_key(text, integer, text, text, text);

-- Odcinek ma tę samą decyzję co serial. Pilnuje tego baza, bo serial zmienia import, moderator i zniknięcie biblioteki.
CREATE FUNCTION availability.episodes_follow_series() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    here boolean := NEW.type = 'series' AND NEW.removed_at IS NULL;
    title uuid := CASE WHEN here THEN NEW.media_id END;
    reason text := CASE WHEN here THEN NEW.pending_reason ELSE 'no_series' END;
BEGIN
    UPDATE availability.copies SET media_id = title, pending_reason = reason
    WHERE instance_id = NEW.instance_id AND series_copy_id = NEW.copy_id AND library_id = NEW.library_id AND removed_at IS NULL
        AND (media_id, pending_reason) IS DISTINCT FROM (title, reason);
    RETURN NULL;
END
$$;
CREATE TRIGGER series_added AFTER INSERT ON availability.copies
    FOR EACH ROW WHEN (NEW.type = 'series') EXECUTE FUNCTION availability.episodes_follow_series();
CREATE TRIGGER series_changed AFTER UPDATE ON availability.copies
    FOR EACH ROW WHEN ('series' IN (OLD.type, NEW.type) AND (OLD.type, OLD.library_id, OLD.media_id, OLD.pending_reason, OLD.removed_at)
        IS DISTINCT FROM (NEW.type, NEW.library_id, NEW.media_id, NEW.pending_reason, NEW.removed_at))
    EXECUTE FUNCTION availability.episodes_follow_series();

GRANT SELECT (type, display_order, series_copy_id, season_number, episode_number, episode_number_end, air_date, episode_title, runtime_minutes)
    ON availability.copies TO filmodex_search;

-- Bez wpisów seriali, bo nie są plikami. Odcinki należą do serialu przez media_id, więc obowiązuje je ta sama zasada co filmy.
CREATE OR REPLACE FUNCTION availability.visible_copies(viewer uuid)
RETURNS TABLE (media_id uuid, instance_id uuid, library_id uuid, copy_id text)
LANGUAGE sql STABLE
AS $$
    SELECT c.media_id, c.instance_id, c.library_id, c.copy_id
    FROM availability.user_assignments a
    JOIN availability.instances i ON i.instance_id = a.instance_id
    JOIN availability.copies c ON c.instance_id = i.instance_id
    JOIN availability.libraries l ON l.instance_id = c.instance_id AND l.library_id = c.library_id
    WHERE a.user_id = viewer AND i.is_active AND i.access_mode = 'assigned'
      AND c.removed_at IS NULL AND c.media_id IS NOT NULL AND c.type <> 'series'
$$;
