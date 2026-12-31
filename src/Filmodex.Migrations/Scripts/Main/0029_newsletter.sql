-- NEWSLETTER

-- Kto się zgodził. Bez wiersza nikt nic nie dostaje, a wiersz powstaje tylko z konta tej osoby.
CREATE TABLE user_data.newsletter_people (
    user_id    uuid PRIMARY KEY,
    agreed_at  timestamptz NOT NULL DEFAULT now(),
    stopped_at timestamptz,
    -- Do linku wypisującego. Osobny od linku powiadomień, więc jedno nie wyłącza drugiego.
    token      uuid NOT NULL UNIQUE DEFAULT gen_random_uuid()
);

CREATE TABLE user_data.newsletters (
    newsletter_id uuid PRIMARY KEY DEFAULT uuidv7(),
    state         text NOT NULL DEFAULT 'draft' CHECK (state IN ('draft', 'scheduled', 'sending', 'paused', 'done', 'stopped')),
    -- Rośnie przy każdym zapisie, żeby dwie otwarte karty nie nadpisały sobie szkicu.
    version       integer NOT NULL DEFAULT 1,
    kind          text NOT NULL DEFAULT 'template' CHECK (kind IN ('template', 'html')),
    -- Dokładnie to, co wpisał administrator: {"pl": {...}, "en": {...}}.
    content       jsonb NOT NULL DEFAULT '{}',
    -- To samo po oczyszczeniu, gotowe do wysłania. Worker i podgląd widzą tylko to.
    prepared      jsonb NOT NULL DEFAULT '{}',
    -- Tytuły w wybranej kolejności i okres, z którego pochodzą.
    titles        uuid[] NOT NULL DEFAULT '{}',
    since         timestamptz NOT NULL,
    until         timestamptz NOT NULL,
    show_max      integer NOT NULL DEFAULT 20 CHECK (show_max BETWEEN 1 AND 50),
    -- Kto nie ma żadnej nowości: sama treść albo nic.
    when_empty    text NOT NULL DEFAULT 'text' CHECK (when_empty IN ('text', 'nothing')),
    created_at    timestamptz NOT NULL DEFAULT now(),
    changed_at    timestamptz NOT NULL DEFAULT now(),
    scheduled_at  timestamptz,
    started_at    timestamptz,
    finished_at   timestamptz,
    -- Wynik. Kto dostał, a kto nie, znika po zakończeniu.
    people        integer NOT NULL DEFAULT 0,
    sent          integer NOT NULL DEFAULT 0,
    failed        integer NOT NULL DEFAULT 0,
    skipped       integer NOT NULL DEFAULT 0,
    -- Ostatni błąd poczty, bez adresu odbiorcy.
    error         text,
    CHECK ((state = 'scheduled') = (scheduled_at IS NOT NULL)),
    CHECK (since < until)
);
-- Naraz wychodzi jeden newsletter.
CREATE UNIQUE INDEX newsletters_active ON user_data.newsletters ((true)) WHERE state IN ('sending', 'paused');

CREATE TABLE user_data.newsletter_mails (
    mail_id       uuid PRIMARY KEY DEFAULT uuidv7(),
    newsletter_id uuid NOT NULL REFERENCES user_data.newsletters ON DELETE CASCADE,
    -- NULL po usunięciu konta.
    user_id       uuid,
    -- Próbny mail do siebie. Nie liczy się do wyniku.
    is_test       boolean NOT NULL DEFAULT false,
    state         text NOT NULL DEFAULT 'waiting' CHECK (state IN ('waiting', 'queued', 'sent', 'failed', 'skipped')),
    created_at    timestamptz NOT NULL DEFAULT now(),
    queued_at     timestamptz
);
CREATE UNIQUE INDEX newsletter_mails_once ON user_data.newsletter_mails (newsletter_id, user_id) WHERE NOT is_test;
CREATE INDEX newsletter_mails_state ON user_data.newsletter_mails (newsletter_id, state);
CREATE INDEX newsletter_mails_user ON user_data.newsletter_mails (user_id);

CREATE TABLE user_data.newsletter_settings (
    only_row   boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    per_minute integer NOT NULL DEFAULT 30 CHECK (per_minute BETWEEN 1 AND 600)
);
INSERT INTO user_data.newsletter_settings DEFAULT VALUES;

-- Do szukania tego, co doszło w podanym okresie.
CREATE INDEX copies_arrived ON availability.copies (arrived_at) WHERE media_id IS NOT NULL AND removed_at IS NULL AND type <> 'series';

-- Do kogo newsletter w ogóle może iść w tej chwili.
CREATE FUNCTION user_data.newsletter_readers() RETURNS TABLE (user_id uuid)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT u.user_id FROM user_data.newsletter_people p JOIN identity.users u USING (user_id)
    WHERE p.stopped_at IS NULL AND u.blocked_at IS NULL AND u.email_verified_at IS NOT NULL AND NOT u.is_test_account
$$;

-- Serwery tej osoby. NULL: wszystkie działające, do podpowiedzi i podglądu.
CREATE FUNCTION user_data.newsletter_servers(person uuid) RETURNS uuid[]
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
RETURN ARRAY(SELECT i.instance_id FROM availability.instances i WHERE i.is_active AND (person IS NULL
    OR i.access_mode = 'assigned' AND EXISTS (SELECT FROM availability.user_assignments a WHERE a.user_id = person AND a.instance_id = i.instance_id)));

-- Co z tych tytułów jest nowością na tych serwerach. Zasada jest taka jak w „Nowo dodanych”: liczy się pierwszy plik,
-- więc lepsza jakość ani drugi serwer nie robią z tytułu nowości, a zastany zbiór nowego serwera nią nie jest.
-- chosen NULL: wszystko z tego okresu, od najnowszych. total liczy też tytuły ponad limit.
CREATE FUNCTION user_data.newsletter_news(chosen uuid[], since timestamptz, until timestamptz, places uuid[], show_max integer) RETURNS TABLE (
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
        (SELECT title FROM catalog.media_titles x WHERE x.media_id = l.media_id ORDER BY language = 'pl' DESC, language = 'en' DESC, language LIMIT 1),
        (SELECT title FROM catalog.media_titles x WHERE x.media_id = l.media_id ORDER BY language = 'en' DESC, language LIMIT 1),
        l.year, ARRAY(SELECT i.name FROM availability.instances i WHERE i.instance_id = ANY (l.here) ORDER BY i.name), l.episodes, coalesce(l.seasons, '{}'),
        (SELECT c.sha256 FROM catalog.covers c WHERE c.sha256 = l.cover_sha256 AND c.data IS NOT NULL), l.arrived, l.total
    FROM listed l WHERE l.place <= $5 ORDER BY l.place
$$;

-- Zaczyna wysyłkę: ustala listę odbiorców. Drugi newsletter w tym czasie odrzuca indeks newsletters_active.
CREATE FUNCTION user_data.start_newsletter(newsletter uuid) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER SET search_path = ''
AS $$
DECLARE
    amount integer;
BEGIN
    UPDATE user_data.newsletters SET state = 'sending', scheduled_at = NULL, started_at = now()
    WHERE newsletter_id = newsletter AND state IN ('draft', 'scheduled');
    IF NOT FOUND THEN RETURN NULL; END IF;
    INSERT INTO user_data.newsletter_mails (newsletter_id, user_id) SELECT newsletter, r.user_id FROM user_data.newsletter_readers() r;
    GET DIAGNOSTICS amount = ROW_COUNT;
    UPDATE user_data.newsletters SET people = amount WHERE newsletter_id = newsletter;
    RETURN amount;
END
$$;

-- Usunięte konto: wysłane maile zostają w liczbach, ale już bez osoby.
CREATE FUNCTION user_data.forget_newsletter_person(person uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path = ''
AS $$
    DELETE FROM user_data.newsletter_people WHERE user_id = person;
    UPDATE user_data.newsletter_mails SET user_id = NULL, state = CASE WHEN state IN ('waiting', 'queued') THEN 'skipped' ELSE state END WHERE user_id = person;
$$;
GRANT EXECUTE ON FUNCTION user_data.newsletter_readers(), user_data.newsletter_servers(uuid), user_data.newsletter_news(uuid[], timestamptz, timestamptz, uuid[], integer),
    user_data.start_newsletter(uuid), user_data.forget_newsletter_person(uuid) TO filmodex_user_data;

-- DLA WORKERA: tylko newsletter, który właśnie wysyła, i tylko pod adres, który nadal należy do tej osoby.

-- Pusto, gdy odbiorca się wypisał, zmienił adres, jest zablokowany albo newsletter zakończono.
CREATE FUNCTION availability.newsletter_mail(mail uuid, recipient text) RETURNS TABLE (is_paused boolean, prepared text, kind text, show_max integer, when_empty text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT n.state = 'paused' AND NOT m.is_test, n.prepared::text, n.kind, n.show_max, CASE WHEN m.is_test THEN 'text' ELSE n.when_empty END
    FROM user_data.newsletter_mails m JOIN user_data.newsletters n USING (newsletter_id)
    JOIN identity.users u ON u.user_id = m.user_id AND u.email = recipient AND u.blocked_at IS NULL AND u.email_verified_at IS NOT NULL AND NOT u.is_test_account
    WHERE m.mail_id = mail AND CASE WHEN m.is_test THEN u.is_main_admin
        ELSE n.state IN ('sending', 'paused') AND EXISTS (SELECT FROM user_data.newsletter_people p WHERE p.user_id = m.user_id AND p.stopped_at IS NULL) END
$$;

CREATE FUNCTION availability.newsletter_titles(mail uuid) RETURNS TABLE (
    media_id uuid, type text, title_pl text, title_en text, year integer, servers text[], episodes integer, seasons integer[], cover text, arrived_at timestamptz, total integer)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = ''
AS $$
    SELECT t.* FROM user_data.newsletter_mails m JOIN user_data.newsletters n USING (newsletter_id)
    CROSS JOIN LATERAL user_data.newsletter_news(n.titles, n.since, n.until, user_data.newsletter_servers(m.user_id), n.show_max) t
    WHERE m.mail_id = mail AND m.user_id IS NOT NULL
$$;
GRANT EXECUTE ON FUNCTION availability.newsletter_mail(uuid, text), availability.newsletter_titles(uuid) TO filmodex_availability;
