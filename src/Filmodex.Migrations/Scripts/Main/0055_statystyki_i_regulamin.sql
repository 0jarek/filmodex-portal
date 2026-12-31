-- STATYSTYKI

-- Ostatnia aktywność osoby. Dotąd znała ją tylko sesja, więc po wylogowaniu ginęła.
ALTER TABLE identity.users ADD COLUMN last_seen_at timestamptz;
UPDATE identity.users u SET last_seen_at = greatest(
    (SELECT max(s.last_seen_at) FROM identity.sessions s WHERE s.user_id = u.user_id),
    (SELECT max(a.created_at) FROM identity.audit a WHERE a.actor_id = u.user_id AND a.action = 'signed_in'));
CREATE INDEX audit_signed_in ON identity.audit (actor_id, created_at) WHERE action = 'signed_in';

-- PRYWATNOŚĆ, CIASTECZKA I REGULAMIN

-- Kto prowadzi portal i która wersja regulaminu obowiązuje. Zawsze jeden wiersz.
CREATE TABLE identity.legal (
    only_row         boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    operator_name    text CHECK (operator_name <> ''),
    operator_address text CHECK (operator_address <> ''),
    contact          text CHECK (contact <> ''),
    -- Rośnie tylko wtedy, gdy administrator uzna zmianę za istotną. Wtedy portal pyta wszystkich jeszcze raz.
    terms_version    integer NOT NULL DEFAULT 1 CHECK (terms_version > 0),
    terms_changed_at timestamptz NOT NULL DEFAULT now()
);
INSERT INTO identity.legal DEFAULT VALUES;

-- Teksty zmienione przez administratora, już oczyszczone. Bez wpisu obowiązuje tekst domyślny z programu.
CREATE TABLE identity.legal_texts (
    page       text NOT NULL CHECK (page IN ('privacy', 'cookies', 'terms')),
    language   text NOT NULL CHECK (language IN ('pl', 'en')),
    html       text NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (page, language)
);

ALTER TABLE identity.users
    ADD COLUMN terms_version     integer,
    ADD COLUMN terms_accepted_at timestamptz,
    ADD CONSTRAINT users_terms CHECK ((terms_version IS NULL) = (terms_accepted_at IS NULL));
