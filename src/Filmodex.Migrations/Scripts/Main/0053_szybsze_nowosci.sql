-- SZYBSZE „NOWO DODANE” PRZY DUŻEJ BIBLIOTECE

-- Wynik jest ten sam co w 0023. Warunki z visible_copies są tu powtórzone, bo złączenie jej z tabelą kopii czytało każdą kopię dwa razy.
-- MATERIALIZED każe bazie najpierw ustalić biblioteki tej osoby, a potem przejść kopie raz.
-- kind: movie albo episode. Bez niego oba rodzaje. Filmów jest zwykle kilka razy mniej niż odcinków, więc nie warto liczyć ich razem.
DROP FUNCTION availability.arrivals(uuid);
CREATE FUNCTION availability.arrivals(viewer uuid, kind text DEFAULT NULL)
RETURNS TABLE (media_id uuid, type text, season integer, episode integer, arrived_at timestamptz, here_since timestamptz)
LANGUAGE sql STABLE ROWS 5000 SET jit = off
AS $$
    WITH mine AS MATERIALIZED (
        SELECT l.instance_id, l.library_id, a.created_at
        FROM availability.user_assignments a
        JOIN availability.instances i ON i.instance_id = a.instance_id
        JOIN availability.libraries l ON l.instance_id = i.instance_id
        WHERE a.user_id = viewer AND i.is_active AND i.access_mode = 'assigned'
    )
    SELECT c.media_id, c.type, c.season_number, c.episode_number,
        min(coalesce(c.arrived_at, '-infinity')), min(greatest(c.first_seen_at, mine.created_at))
    FROM mine JOIN availability.copies c ON c.instance_id = mine.instance_id AND c.library_id = mine.library_id
    WHERE c.removed_at IS NULL AND c.media_id IS NOT NULL AND c.type <> 'series' AND (kind IS NULL OR c.type = kind)
    GROUP BY c.media_id, c.type, c.season_number, c.episode_number,
        CASE WHEN c.type = 'episode' AND c.episode_number IS NULL THEN coalesce(c.air_date::text, c.episode_title, c.copy_id) END
$$;
REVOKE EXECUTE ON FUNCTION availability.arrivals(uuid, text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION availability.arrivals(uuid, text) TO filmodex_search;

-- „Czy mam ten tytuł” sprawdza prawie każda lista. Z tym indeksem baza nie czyta do tego wszystkich plików.
CREATE INDEX copies_visible ON availability.copies (instance_id, library_id, media_id)
    WHERE removed_at IS NULL AND media_id IS NOT NULL AND type <> 'series';

-- Podzapytanie zamiast złączenia: przy złączeniu baza szukała wpisanego słowa w odcinkach osobno dla każdego serialu. Wynik jest ten sam.
CREATE OR REPLACE VIEW catalog.known_episodes AS
SELECT e.media_id, e.season_number, e.episode_number, e.air_date, e.title_pl, e.title_en, e.search_titles, e.runtime_minutes
FROM catalog.episodes e
WHERE e.source = 'tvdb'
    AND (EXISTS (SELECT FROM catalog.tvdb t WHERE t.media_id = e.media_id AND t.enabled AND t.found AND t.checked_at IS NOT NULL)) IS TRUE;
