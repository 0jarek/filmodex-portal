-- Avatar osoby. Bez wiersza portal pokazuje domyślny, ten sam co osobie, której nie wolno zobaczyć własnego.

ALTER TABLE user_data.preferences ADD COLUMN avatar_visibility text NOT NULL DEFAULT 'me' CHECK (avatar_visibility IN ('me', 'friends', 'everyone'));

-- ready: nazwa obrazka z gotowej listy, którą zna tylko WWW (web/src/avatars.tsx). image: mały WebP zapisany od nowa przez portal.
CREATE TABLE user_data.avatars (
    user_id    uuid PRIMARY KEY,
    kind       text NOT NULL CHECK (kind IN ('ready', 'file', 'google')),
    ready      text CHECK (ready ~ '^[a-z][a-z0-9-]{0,29}$' AND ready !~ '\n'),
    image      bytea CHECK (octet_length(image) <= 200000),
    -- Kiedy ostatnio pytaliśmy Google. Najwyżej raz na dobę.
    google_at  timestamptz,
    changed_at timestamptz NOT NULL DEFAULT now(),
    CHECK ((kind = 'ready') = (ready IS NOT NULL) AND (kind = 'ready') = (image IS NULL))
);

-- Zdjęcie konta Google do pobrania. Sama ścieżka: serwer jest wpisany w workerze na stałe.
CREATE TABLE user_data.avatar_downloads (
    download_id uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    user_id     uuid PRIMARY KEY,
    path        text CHECK (path ~ '^/[A-Za-z0-9_./=-]+$' AND path !~ '\n' AND length(path) <= 1001),
    -- Odświeżenie po logowaniu. Gdy się nie uda, zostaje poprzednie zdjęcie i nikt o tym nie słyszy.
    refresh     boolean NOT NULL,
    attempts    integer NOT NULL DEFAULT 0,
    next_at     timestamptz NOT NULL DEFAULT now(),
    failed      boolean NOT NULL DEFAULT false
);

-- Jedyne miejsce z regułą, kto widzi czyj avatar. Nie ma wyjątku dla administratora.
CREATE FUNCTION user_data.visible_avatars(viewer uuid, people uuid[]) RETURNS TABLE (user_id uuid, ready text, image bytea)
LANGUAGE sql STABLE SET search_path = ''
AS $$
    SELECT a.user_id, a.ready, a.image FROM user_data.avatars a LEFT JOIN user_data.preferences p USING (user_id)
    WHERE a.user_id = ANY (people) AND (a.user_id = viewer OR CASE p.avatar_visibility
        WHEN 'everyone' THEN NOT user_data.apart(viewer, a.user_id)
        WHEN 'friends' THEN a.user_id IN (SELECT user_data.circle(viewer))
        ELSE false END)
$$;

-- Worker nie wie, czyje to zdjęcie: dostaje losowy numer i ścieżkę.
CREATE FUNCTION catalog.next_avatar() RETURNS TABLE (download_id uuid, path text)
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    UPDATE user_data.avatar_downloads d SET attempts = d.attempts + 1, next_at = now() + interval '2 minutes'
    WHERE d.user_id = (SELECT n.user_id FROM user_data.avatar_downloads n WHERE NOT n.failed AND n.next_at <= now()
            AND EXISTS (SELECT FROM identity.settings WHERE google_client_id IS NOT NULL)
        ORDER BY n.next_at LIMIT 1 FOR UPDATE SKIP LOCKED)
    RETURNING d.download_id, d.path
$$;

-- Gdy osoba w międzyczasie wybrała coś innego, wiersza już nie ma i zdjęcie przepada.
CREATE FUNCTION catalog.save_avatar(download uuid, picture bytea) RETURNS void
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    WITH done AS (DELETE FROM user_data.avatar_downloads WHERE download_id = download RETURNING user_id)
    INSERT INTO user_data.avatars (user_id, kind, image, google_at) SELECT user_id, 'google', picture, now() FROM done
    ON CONFLICT (user_id) DO UPDATE SET kind = 'google', ready = NULL, image = excluded.image, google_at = now(), changed_at = now()
$$;

-- final: ponawianie nic nie da. Bez tego kończymy po piątej próbie.
CREATE FUNCTION catalog.fail_avatar(download uuid, final boolean) RETURNS void
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path = ''
AS $$
    WITH over AS (
        DELETE FROM user_data.avatar_downloads WHERE download_id = download AND refresh AND (final OR attempts >= 5) RETURNING user_id
    ), seen AS (UPDATE user_data.avatars a SET google_at = now() FROM over WHERE a.user_id = over.user_id)
    UPDATE user_data.avatar_downloads SET failed = true, path = NULL WHERE download_id = download AND NOT refresh AND (final OR attempts >= 5)
$$;

REVOKE EXECUTE ON FUNCTION user_data.visible_avatars(uuid, uuid[]), catalog.next_avatar(), catalog.save_avatar(uuid, bytea), catalog.fail_avatar(uuid, boolean) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION user_data.visible_avatars(uuid, uuid[]) TO filmodex_user_data;
GRANT EXECUTE ON FUNCTION catalog.next_avatar(), catalog.save_avatar(uuid, bytea), catalog.fail_avatar(uuid, boolean) TO filmodex_catalog;
