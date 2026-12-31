-- AUTOMATYCZNE KOPIE ZAPASOWE

CREATE SCHEMA backup;
GRANT USAGE ON SCHEMA backup TO filmodex_identity, filmodex_backup;

CREATE TABLE backup.settings (
    only_row       boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    -- Po tym portal poznaje swoje kopie. Cudzych i ręcznych nie usuwa.
    install_id     uuid NOT NULL DEFAULT gen_random_uuid(),
    enabled        boolean NOT NULL DEFAULT false,
    -- NULL: codziennie. 1 to poniedziałek, 7 niedziela.
    weekday        integer CHECK (weekday BETWEEN 1 AND 7),
    hour           integer NOT NULL DEFAULT 3 CHECK (hour BETWEEN 0 AND 23),
    minute         integer NOT NULL DEFAULT 0 CHECK (minute BETWEEN 0 AND 59),
    time_zone      text NOT NULL DEFAULT 'Europe/Warsaw',
    keep_daily     integer NOT NULL DEFAULT 7 CHECK (keep_daily BETWEEN 1 AND 60),
    keep_weekly    integer NOT NULL DEFAULT 4 CHECK (keep_weekly BETWEEN 0 AND 60),
    keep_monthly   integer NOT NULL DEFAULT 6 CHECK (keep_monthly BETWEEN 0 AND 60),
    -- Terminów sprzed tej chwili nie nadrabiamy.
    changed_at     timestamptz NOT NULL DEFAULT now(),
    -- Znacznik folderu wskazanego przez administratora. Pusty punkt montowania go nie ma.
    folder_id      uuid,
    -- Administrator właśnie potwierdził folder, więc wolno zapisać w nim znacznik.
    folder_accept  boolean NOT NULL DEFAULT false,
    -- Skrót kluczy, które administrator zapisał osobno. Po zmianie kluczy portal przypomina od nowa.
    keys_saved     text,
    notified_at    timestamptz
);
INSERT INTO backup.settings DEFAULT VALUES;

-- Co ostatnio widział proces kopii.
CREATE TABLE backup.folder (
    only_row    boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    checked_at  timestamptz,
    status      text NOT NULL DEFAULT 'unconfirmed' CHECK (status IN ('ok', 'unconfirmed', 'missing', 'changed', 'readonly')),
    free_bytes  bigint,
    total_bytes bigint,
    -- Prawda tylko wtedy, gdy na pewno jest to ten sam dysk co baza.
    same_disk   boolean NOT NULL DEFAULT false
);
INSERT INTO backup.folder DEFAULT VALUES;

CREATE TABLE backup.runs (
    run_id      uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kind        text NOT NULL CHECK (kind IN ('schedule', 'manual')),
    status      text NOT NULL CHECK (status IN ('queued', 'running', 'done', 'failed')),
    error       text,
    -- Nazwa folderu z kopią.
    name        text UNIQUE,
    bytes       bigint,
    created_at  timestamptz NOT NULL DEFAULT now(),
    finished_at timestamptz,
    -- Kopii nie ma już w folderze: usunęła ją rotacja albo człowiek.
    removed_at  timestamptz
);
CREATE UNIQUE INDEX runs_one_at_a_time ON backup.runs ((true)) WHERE status IN ('queued', 'running');
CREATE INDEX runs_created_at ON backup.runs (created_at DESC);

GRANT SELECT, UPDATE ON backup.settings, backup.folder TO filmodex_backup;
GRANT SELECT, INSERT, UPDATE, DELETE ON backup.runs TO filmodex_backup;
GRANT SELECT, UPDATE ON backup.settings TO filmodex_identity;
GRANT SELECT ON backup.folder TO filmodex_identity;
GRANT SELECT, INSERT ON backup.runs TO filmodex_identity;
