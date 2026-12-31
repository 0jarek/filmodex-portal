-- KATALOG: OKŁADKI

-- Zmniejszona okładka zapisana pod skrótem oryginału, który przysłał plugin.
CREATE TABLE catalog.covers (
    sha256     text PRIMARY KEY,
    -- NULL oznacza plik odrzucony, o który nie prosimy ponownie.
    data       bytea,
    created_at timestamptz NOT NULL DEFAULT now()
);
-- WebP jest już skompresowany.
ALTER TABLE catalog.covers ALTER COLUMN data SET STORAGE EXTERNAL;
GRANT SELECT ON catalog.covers TO filmodex_search;

ALTER TABLE catalog.media
    -- Wybrana okładka i instancja, którą o nią prosimy.
    ADD COLUMN cover_sha256 text,
    ADD COLUMN cover_instance_id uuid,
    -- Pola rozszerzone niezależne od języka. Kraje przychodzą z Jellyfina po angielsku.
    ADD COLUMN runtime_minutes integer,
    ADD COLUMN community_rating numeric(3, 1),
    ADD COLUMN countries jsonb;
CREATE INDEX media_cover ON catalog.media (cover_sha256);

UPDATE catalog.media m SET cover_sha256 = c.cover_sha256, cover_instance_id = c.instance_id
FROM (
    SELECT DISTINCT ON (media_id) media_id, cover_sha256, instance_id FROM availability.copies
    WHERE removed_at IS NULL AND cover_sha256 IS NOT NULL ORDER BY media_id, updated_at
) c
WHERE c.media_id = m.media_id;

-- KATALOG: POLA ROZSZERZONE W JĘZYKU BIBLIOTEKI

CREATE TABLE catalog.media_details (
    media_id           uuid NOT NULL REFERENCES catalog.media,
    -- 'und', gdy plugin nie podał języka.
    language           text NOT NULL,
    overview           text,
    genres             jsonb,
    age_rating         text,
    people             jsonb,
    -- Ta instancja może zmieniać wartości, inne tylko uzupełniają braki.
    source_instance_id uuid,
    PRIMARY KEY (media_id, language)
);
GRANT SELECT ON catalog.media_details TO filmodex_search;

-- Ustawienia importu dla całego portalu. Zawsze jeden wiersz.
CREATE TABLE catalog.import_settings (
    id         boolean PRIMARY KEY DEFAULT true CHECK (id),
    fields     text[] NOT NULL DEFAULT '{}',
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by uuid
);
INSERT INTO catalog.import_settings DEFAULT VALUES;

-- DOSTĘPNOŚĆ: ZMIANY PRZYROSTOWE

ALTER TABLE availability.sync_jobs
    DROP CONSTRAINT sync_jobs_kind_check,
    ADD CONSTRAINT sync_jobs_kind_check CHECK (kind IN ('libraries', 'run_start', 'batch', 'complete', 'changes'));

-- Usunięcie może wyprzedzić dane kopii z trwającego przebiegu. Wtedy zapisujemy sam ślad, bez danych.
ALTER TABLE availability.copies
    ALTER COLUMN library_id DROP NOT NULL,
    ALTER COLUMN source_title DROP NOT NULL,
    DROP CONSTRAINT copies_check,
    ADD CONSTRAINT copies_complete CHECK (removed_at IS NOT NULL OR (
        library_id IS NOT NULL AND source_title IS NOT NULL AND (media_id IS NULL) = (pending_reason IS NOT NULL)));
