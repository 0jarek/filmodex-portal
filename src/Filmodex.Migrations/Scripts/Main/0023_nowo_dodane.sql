-- NOWO DODANE

-- settled: pierwszy pełny przebieg z tej biblioteki jest już za nami. Pliki, które przyszły wcześniej, to zastany zbiór, a nie nowości.
ALTER TABLE availability.libraries
    ADD COLUMN since_revision bigint NOT NULL DEFAULT 0,
    ADD COLUMN settled boolean NOT NULL DEFAULT false;
UPDATE availability.libraries l SET settled = true
FROM availability.instances i WHERE i.instance_id = l.instance_id AND i.last_sync_at IS NOT NULL;

ALTER TABLE availability.copies
    -- Data dodania według Jellyfina. Zwykle to data pliku.
    ADD COLUMN added_at timestamptz,
    -- Kiedy portal pierwszy raz zobaczył ten tytuł na tym serwerze. '-infinity' to kopie sprzed tej migracji.
    ADD COLUMN first_seen_at timestamptz NOT NULL DEFAULT '-infinity',
    -- Data dla „Nowo dodanych”, ustalona raz. NULL: zastany plik bez daty. '-infinity': kolejny plik tytułu, który miał już nieznaną datę.
    ADD COLUMN arrived_at timestamptz;
ALTER TABLE availability.copies ALTER COLUMN first_seen_at SET DEFAULT now();
GRANT SELECT (first_seen_at, arrived_at) ON availability.copies TO filmodex_search;

-- Także usunięte kopie, bo po zmianie nazwy pliku stara mówi, że tytuł nie jest nowy.
CREATE INDEX copies_title ON availability.copies (instance_id, media_id, season_number, episode_number) WHERE media_id IS NOT NULL;

-- Od kiedy dana osoba ma na swoich serwerach film albo odcinek. Liczy się pierwszy plik, więc lepsza jakość ani drugi serwer nie robią z tytułu nowości.
-- SET nie pozwala wkleić funkcji do zapytania. Bez tego PostgreSQL zakłada jeden wiersz zamiast ROWS i sortowanie trwa trzy razy dłużej.
-- arrived_at równe '-infinity' oznacza tytuł, który był wcześniej i nie wiadomo, od kiedy.
CREATE FUNCTION availability.arrivals(viewer uuid)
RETURNS TABLE (media_id uuid, type text, season integer, episode integer, arrived_at timestamptz, here_since timestamptz)
LANGUAGE sql STABLE ROWS 5000 SET jit = off
AS $$
    SELECT v.media_id, c.type, c.season_number, c.episode_number,
        min(coalesce(c.arrived_at, '-infinity')), min(greatest(c.first_seen_at, a.created_at))
    FROM availability.visible_copies(viewer) v
    JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
    JOIN availability.user_assignments a ON a.user_id = viewer AND a.instance_id = v.instance_id
    GROUP BY v.media_id, c.type, c.season_number, c.episode_number,
        CASE WHEN c.type = 'episode' AND c.episode_number IS NULL THEN coalesce(c.air_date::text, c.episode_title, c.copy_id) END
$$;

-- Tytuły, których ta osoba nie ma na swoich serwerach. Celowo nie mówi, na którym serwerze są.
CREATE FUNCTION availability.arrivals_elsewhere(viewer uuid)
RETURNS TABLE (media_id uuid, arrived_at timestamptz)
LANGUAGE sql STABLE ROWS 1000 SET jit = off
AS $$
    SELECT c.media_id, min(coalesce(c.arrived_at, '-infinity'))
    FROM availability.copies c
    JOIN availability.instances i ON i.instance_id = c.instance_id
    JOIN availability.libraries l ON l.instance_id = c.instance_id AND l.library_id = c.library_id
    WHERE i.is_active AND i.access_mode = 'assigned' AND c.removed_at IS NULL AND c.media_id IS NOT NULL AND c.type <> 'series'
        AND c.media_id NOT IN (SELECT v.media_id FROM availability.visible_copies(viewer) v)
    GROUP BY c.media_id
$$;
GRANT EXECUTE ON FUNCTION availability.arrivals(uuid), availability.arrivals_elsewhere(uuid) TO filmodex_search;
