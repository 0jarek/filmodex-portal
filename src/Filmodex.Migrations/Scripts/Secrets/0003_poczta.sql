-- Klucz publiczny workera. API szyfruje nim to, czego samo nie może potem odczytać.
CREATE TABLE integration.worker_public_key (
    only_row    boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    key_version text NOT NULL,
    public_key  bytea NOT NULL CHECK (length(public_key) = 32)
);
GRANT SELECT, INSERT, UPDATE ON integration.worker_public_key TO filmodex_secrets_worker;
GRANT SELECT ON integration.worker_public_key TO filmodex_secrets_api;

-- Hasło jest osobno, w integration.worker_secrets.
CREATE TABLE integration.smtp_settings (
    only_row       boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    host           text NOT NULL,
    port           integer NOT NULL CHECK (port BETWEEN 1 AND 65535),
    security       text NOT NULL CHECK (security IN ('starttls', 'tls', 'none')),
    username       text,
    sender_address text NOT NULL,
    sender_name    text NOT NULL,
    -- Bez szyfrowania nie ma logowania, bo hasło poszłoby otwartym tekstem.
    CHECK (security <> 'none' OR username IS NULL)
);
GRANT SELECT, INSERT, UPDATE, DELETE ON integration.smtp_settings TO filmodex_secrets_api;
GRANT SELECT ON integration.smtp_settings TO filmodex_secrets_worker;

-- Kolejka i dziennik poczty. Treść zawiera link, więc jest zaszyfrowana kluczem workera i znika po zakończeniu.
CREATE TABLE integration.mail_queue (
    mail_id         uuid PRIMARY KEY,
    kind            text NOT NULL,
    recipient       text NOT NULL,
    payload         bytea,
    key_version     text NOT NULL,
    status          text NOT NULL DEFAULT 'queued' CHECK (status IN ('queued', 'sent', 'failed')),
    attempts        integer NOT NULL DEFAULT 0,
    error           text,
    created_at      timestamptz NOT NULL DEFAULT now(),
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    expires_at      timestamptz NOT NULL,
    finished_at     timestamptz,
    CHECK ((status = 'queued') = (payload IS NOT NULL))
);
CREATE INDEX mail_queue_next ON integration.mail_queue (next_attempt_at) WHERE status = 'queued';
GRANT INSERT, DELETE ON integration.mail_queue TO filmodex_secrets_api;
GRANT SELECT (mail_id, kind, recipient, status, attempts, error, created_at, next_attempt_at, finished_at)
    ON integration.mail_queue TO filmodex_secrets_api;
GRANT SELECT ON integration.mail_queue TO filmodex_secrets_worker;
GRANT UPDATE (payload, status, attempts, error, next_attempt_at, finished_at) ON integration.mail_queue TO filmodex_secrets_worker;
