-- KATALOG: RĘCZNE ZMIANY

ALTER TABLE catalog.media
    -- Pola poprawione ręcznie. Import ich nie zmienia, także gdy są puste.
    ADD COLUMN manual_fields text[] NOT NULL DEFAULT '{}',
    ADD COLUMN is_announcement boolean NOT NULL DEFAULT false,
    -- Filmów nie kasujemy, bo mogą na nie wskazywać listy użytkowników.
    ADD COLUMN hidden_at timestamptz;

ALTER TABLE catalog.media_details ADD COLUMN manual_fields text[] NOT NULL DEFAULT '{}';

-- Wyłączone: nowe filmy z ID też czekają na decyzję.
ALTER TABLE catalog.import_settings ADD COLUMN auto_add boolean NOT NULL DEFAULT true;

-- Jeden wiersz to jedna zmiana jednego pola albo jedna decyzja. Wyszukiwarka nie ma tu dostępu,
-- bo decyzje zawierają tytuły pozycji, które mogą być nazwami plików.
CREATE TABLE catalog.history (
    history_id  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    position    bigint GENERATED ALWAYS AS IDENTITY UNIQUE,
    -- Zmiany wykonane razem.
    batch_id    uuid NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    -- Kto: użytkownik albo, gdy pusty, import z tej instancji.
    user_id     uuid,
    instance_id uuid,
    media_id    uuid REFERENCES catalog.media,
    action      text NOT NULL CHECK (action IN ('create', 'edit', 'decision', 'undo')),
    field       text,
    language    text NOT NULL DEFAULT '',
    old         jsonb,
    new         jsonb,
    undone_at   timestamptz
);
CREATE INDEX history_media ON catalog.history (media_id, position);
CREATE INDEX history_batch ON catalog.history (batch_id);

-- DOSTĘPNOŚĆ: ROZSTRZYGNIĘCIA

-- Wspólny klucz wszystkich wersji tego samego filmu na serwerze: ID, a gdy ich brak, tytuł i rok.
CREATE FUNCTION availability.match_key(title text, year integer, imdb text, tmdb text, tvdb text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN CASE WHEN coalesce(imdb, tmdb, tvdb) IS NULL THEN 'title:' || coalesce(year::text, '') || ':' || lower(title)
            ELSE 'id:' || coalesce(imdb, '') || ':' || coalesce(tmdb, '') || ':' || coalesce(tvdb, '') END;
GRANT EXECUTE ON FUNCTION availability.match_key(text, integer, text, text, text) TO filmodex_availability;

CREATE TABLE availability.decisions (
    decision_id uuid PRIMARY KEY,
    instance_id uuid NOT NULL REFERENCES availability.instances,
    match_key   text NOT NULL,
    action      text NOT NULL CHECK (action IN ('match', 'ignore')),
    media_id    uuid,
    decided_by  uuid NOT NULL,
    decided_at  timestamptz NOT NULL DEFAULT now(),
    UNIQUE (instance_id, match_key),
    CHECK ((action = 'match') = (media_id IS NOT NULL))
);

ALTER TABLE availability.copies
    ADD COLUMN match_key text GENERATED ALWAYS AS (
        availability.match_key(source_title, source_year, source_imdb, source_tmdb, source_tvdb)) STORED,
    -- Decyzja zastosowana do tej kopii. Obowiązuje też po zmianie tytułu, dopóki ID są te same.
    ADD COLUMN decision_id uuid,
    DROP CONSTRAINT copies_pending_reason_check,
    ADD CONSTRAINT copies_pending_reason_check CHECK (pending_reason IN ('missing_id', 'conflict', 'new_film', 'ignored'));
CREATE INDEX copies_match_key ON availability.copies (instance_id, match_key);
