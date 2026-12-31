-- KATALOG

ALTER TABLE catalog.media
    ADD COLUMN original_title text,
    -- Która instancja dostarczyła rok i tytuł oryginalny. Inna ich nie nadpisuje.
    ADD COLUMN source_instance_id uuid;

-- Typ jest częścią klucza, bo TMDB i TVDB numerują filmy i seriale osobno.
CREATE TABLE catalog.external_ids (
    type     text NOT NULL,
    provider text NOT NULL CHECK (provider IN ('imdb', 'tmdb', 'tvdb')),
    value    text NOT NULL,
    media_id uuid NOT NULL REFERENCES catalog.media,
    PRIMARY KEY (type, provider, value),
    UNIQUE (media_id, provider)
);

CREATE TABLE catalog.media_titles (
    media_id           uuid NOT NULL REFERENCES catalog.media,
    -- 'und', gdy plugin nie podał języka.
    language           text NOT NULL,
    title              text NOT NULL,
    -- Import nie nadpisuje tytułów 'manual' ani pochodzących z innej instancji.
    source             text NOT NULL CHECK (source IN ('import', 'manual')),
    source_instance_id uuid,
    PRIMARY KEY (media_id, language)
);

GRANT SELECT ON catalog.external_ids, catalog.media_titles TO filmodex_search;

-- DOSTĘPNOŚĆ

ALTER TABLE availability.instances
    -- Kopia stanu z bazy sekretów, uzgadniana przez API. Nieaktywna instancja nie ujawnia kopii.
    ADD COLUMN is_active boolean NOT NULL DEFAULT false,
    ADD COLUMN last_revision bigint NOT NULL DEFAULT 0,
    ADD COLUMN last_sync_at timestamptz;

CREATE TABLE availability.libraries (
    instance_id uuid NOT NULL REFERENCES availability.instances,
    library_id  uuid NOT NULL,
    name        text NOT NULL,
    PRIMARY KEY (instance_id, library_id)
);

CREATE TABLE availability.user_assignments (
    user_id     uuid NOT NULL,
    instance_id uuid NOT NULL REFERENCES availability.instances,
    granted_by  uuid NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, instance_id)
);

-- Usunięta kopia zostaje z datą removed_at jako ślad, żeby starsze dane jej nie przywróciły.
CREATE TABLE availability.copies (
    instance_id    uuid NOT NULL REFERENCES availability.instances,
    copy_id        text NOT NULL,
    library_id     uuid NOT NULL,
    -- NULL oznacza, że pozycja czeka na moderację z powodu pending_reason.
    media_id       uuid,
    pending_reason text CHECK (pending_reason IN ('missing_id', 'conflict')),
    revision       bigint NOT NULL,
    last_run_id    uuid,
    updated_at     timestamptz NOT NULL DEFAULT now(),
    removed_at     timestamptz,
    width          integer,
    height         integer,
    video_range    text,
    video_codec    text,
    edition        text,
    audio          jsonb NOT NULL DEFAULT '[]',
    subtitles      jsonb NOT NULL DEFAULT '[]',
    -- Dane źródłowe dla moderacji. Tytuł może być nazwą pliku, więc wyszukiwarka ich nie widzi.
    source_title          text NOT NULL,
    source_original_title text,
    source_language       text,
    source_year           integer,
    source_imdb           text,
    source_tmdb           text,
    source_tvdb           text,
    cover_sha256          text,
    PRIMARY KEY (instance_id, copy_id),
    CHECK ((media_id IS NULL) = (pending_reason IS NOT NULL))
);
CREATE INDEX copies_media_id ON availability.copies (media_id) WHERE removed_at IS NULL;
CREATE INDEX copies_removed_at ON availability.copies (removed_at) WHERE removed_at IS NOT NULL;

GRANT SELECT ON availability.libraries, availability.user_assignments TO filmodex_search;
GRANT SELECT (instance_id, copy_id, library_id, media_id, removed_at,
              width, height, video_range, video_codec, edition, audio, subtitles)
    ON availability.copies TO filmodex_search;

-- Jedyna polityka dostępu do kopii. Każda lista, szczegóły, filtr i licznik mają korzystać z tej funkcji.
-- Nieznany tryb dostępu nie pasuje do żadnego warunku, czyli oznacza brak dostępu.
CREATE FUNCTION availability.visible_copies(viewer uuid)
RETURNS TABLE (media_id uuid, instance_id uuid, library_id uuid, copy_id text)
LANGUAGE sql STABLE
AS $$
    SELECT c.media_id, c.instance_id, c.library_id, c.copy_id
    FROM availability.user_assignments a
    JOIN availability.instances i ON i.instance_id = a.instance_id
    JOIN availability.copies c ON c.instance_id = i.instance_id
    JOIN availability.libraries l ON l.instance_id = c.instance_id AND l.library_id = c.library_id
    WHERE a.user_id = viewer AND i.is_active AND i.access_mode = 'assigned'
      AND c.removed_at IS NULL AND c.media_id IS NOT NULL
$$;
GRANT EXECUTE ON FUNCTION availability.visible_copies(uuid) TO filmodex_search;

-- KOLEJKA IMPORTU

CREATE TABLE availability.sync_runs (
    instance_id         uuid NOT NULL REFERENCES availability.instances,
    run_id              uuid NOT NULL,
    revision            bigint NOT NULL,
    -- open: przyjmuje partie; closing: przyjęto complete; superseded: unieważniony przez nowszy.
    status              text NOT NULL CHECK (status IN ('open', 'closing', 'completed', 'failed', 'superseded')),
    has_invalid_copy_id boolean NOT NULL DEFAULT false,
    created_at          timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (instance_id, run_id)
);

-- Blokada tego wiersza daje jednemu workerowi wyłączność na zadania instancji.
CREATE TABLE availability.sync_queues (
    instance_id        uuid PRIMARY KEY REFERENCES availability.instances,
    libraries_revision bigint NOT NULL DEFAULT 0
);

CREATE TABLE availability.sync_jobs (
    job_id          uuid PRIMARY KEY,
    -- Kolejność przyjęcia. API nadaje ją pod blokadą instancji.
    position        bigint GENERATED ALWAYS AS IDENTITY,
    instance_id     uuid NOT NULL REFERENCES availability.instances,
    kind            text NOT NULL CHECK (kind IN ('libraries', 'run_start', 'batch', 'complete')),
    -- Identyfikator operacji z API pluginu. Powtórzenie trafia na ten sam wiersz.
    operation_key   text NOT NULL,
    body_hash       bytea NOT NULL,
    body            bytea,
    revision        bigint,
    run_id          uuid,
    sequence        integer,
    item_count      integer,
    status          text NOT NULL DEFAULT 'queued' CHECK (status IN ('queued', 'processing', 'done', 'failed')),
    attempts        integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    error           text,
    result          jsonb,
    created_at      timestamptz NOT NULL DEFAULT now(),
    finished_at     timestamptz,
    UNIQUE (instance_id, operation_key)
);
CREATE INDEX sync_jobs_waiting ON availability.sync_jobs (instance_id, position) WHERE status IN ('queued', 'processing');
CREATE INDEX sync_jobs_run ON availability.sync_jobs (instance_id, run_id) WHERE kind = 'batch';
