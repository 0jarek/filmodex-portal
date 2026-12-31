-- Ikona serwera. Każdy ma od początku własną, zapisaną na stałe, więc nie zmienia jej ani nowa nazwa, ani dodanie lub cofnięcie innego serwera.
-- Nazwy ikon i kolorów zna strona (web/src/servers.ts i kolory --server-* w variables.css). Tu są tylko te, z których portal sam wybiera.

CREATE TABLE availability.server_icons (
    instance_id   uuid PRIMARY KEY REFERENCES availability.instances ON DELETE CASCADE,
    default_icon  text NOT NULL,
    default_color text NOT NULL,
    -- Wybór administratora. Puste: domyślna.
    icon          text CHECK (icon ~ '^[a-z][a-z0-9-]{0,29}$' AND icon !~ '\n'),
    color         text CHECK (color ~ '^[a-z][a-z0-9-]{0,29}$' AND color !~ '\n'),
    -- Mały WebP zapisany od nowa przez portal, zamiast ikony i koloru.
    image         bytea CHECK (octet_length(image) <= 200000),
    changed_at    timestamptz NOT NULL DEFAULT now(),
    CHECK ((icon IS NULL) = (color IS NULL) AND (icon IS NULL OR image IS NULL))
);

-- Najpierw para, której nie ma żaden serwer, potem najrzadsza ikona i najrzadszy kolor. Wśród równych wybiera los, a nie kolejność:
-- inaczej administrator jednego serwera poznałby po swojej ikonie, ile serwerów było przed nim.
CREATE FUNCTION availability.give_server_icon(instance uuid) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path = ''
AS $$
BEGIN
    -- Dwa serwery dodane w tej samej chwili nie mogą dostać tej samej ikony.
    PERFORM pg_catalog.pg_advisory_xact_lock(7311592039);
    INSERT INTO availability.server_icons (instance_id, default_icon, default_color)
    SELECT instance, i.name, c.name
    FROM unnest(ARRAY['house', 'sofa', 'projector', 'disc', 'tower', 'lamp', 'tree', 'mountain', 'boat', 'anchor', 'key', 'cup', 'cactus', 'umbrella', 'cat', 'owl', 'fish', 'sun', 'bolt', 'cube']) i (name)
    CROSS JOIN unnest(ARRAY['red', 'orange', 'olive', 'green', 'teal', 'blue', 'violet', 'pink', 'gray']) c (name)
    LEFT JOIN LATERAL (
        SELECT count(*) FILTER (WHERE used.icon = i.name AND used.color = c.name) AS pair, count(*) FILTER (WHERE used.icon = i.name) AS icon, count(*) FILTER (WHERE used.color = c.name) AS color
        FROM (SELECT default_icon AS icon, default_color AS color FROM availability.server_icons UNION ALL SELECT s.icon, s.color FROM availability.server_icons s WHERE s.icon IS NOT NULL) used
    ) taken ON true
    ORDER BY taken.pair, taken.icon, taken.color, random() LIMIT 1
    ON CONFLICT (instance_id) DO NOTHING;
END
$$;

CREATE FUNCTION availability.new_server_icon() RETURNS trigger LANGUAGE plpgsql SET search_path = ''
AS $$ BEGIN PERFORM availability.give_server_icon(NEW.instance_id); RETURN NULL; END $$;

CREATE TRIGGER server_icon AFTER INSERT ON availability.instances FOR EACH ROW EXECUTE FUNCTION availability.new_server_icon();

DO $$ BEGIN PERFORM availability.give_server_icon(instance_id) FROM (SELECT instance_id FROM availability.instances ORDER BY created_at, instance_id) i; END $$;

-- Jedyne miejsce z regułą, kto widzi czyją ikonę: serwery przypisane tej osobie, jak w visible_copies, i te, którymi zarządza. managed NULL: wszystkie.
CREATE FUNCTION availability.visible_server_icons(viewer uuid, managed uuid[])
RETURNS TABLE (instance_id uuid, name text, icon text, color text, image bytea, own boolean)
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT i.instance_id, i.name, coalesce(s.icon, s.default_icon), coalesce(s.color, s.default_color), s.image, s.icon IS NOT NULL OR s.image IS NOT NULL
    FROM availability.instances i JOIN availability.server_icons s USING (instance_id)
    WHERE managed IS NULL OR i.instance_id = ANY (managed)
       OR (i.is_active AND i.access_mode = 'assigned' AND EXISTS (SELECT FROM availability.user_assignments a WHERE a.instance_id = i.instance_id AND a.user_id = viewer))
$$;

REVOKE EXECUTE ON FUNCTION availability.give_server_icon(uuid), availability.new_server_icon(), availability.visible_server_icons(uuid, uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION availability.give_server_icon(uuid), availability.new_server_icon(), availability.visible_server_icons(uuid, uuid[]) TO filmodex_availability;
