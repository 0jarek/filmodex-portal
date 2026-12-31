-- Baza sekretów. Nie ma tu domyślnych uprawnień: każda tabela nadaje je wprost.
CREATE SCHEMA integration;
GRANT USAGE ON SCHEMA integration TO filmodex_secrets_api, filmodex_secrets_worker;
ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;

-- Rejestracja instancji Jellyfina.
CREATE TABLE integration.instances (
    instance_id uuid PRIMARY KEY,
    status      text NOT NULL CHECK (status IN ('pending', 'active', 'blocked', 'revoked')),
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE integration.registration_codes (
    code_hash   bytea PRIMARY KEY,
    -- Ustawione, gdy kod służy do ponownego podłączenia istniejącej instancji.
    instance_id uuid REFERENCES integration.instances,
    created_by  uuid NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    expires_at  timestamptz NOT NULL,
    used_at     timestamptz
);

-- 'pending' to nowy sekret po rotacji, dopóki plugin go nie użyje.
CREATE TABLE integration.instance_secrets (
    instance_id uuid NOT NULL REFERENCES integration.instances,
    slot        text NOT NULL CHECK (slot IN ('current', 'pending')),
    ciphertext  bytea NOT NULL,
    key_version text NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    expires_at  timestamptz,
    PRIMARY KEY (instance_id, slot),
    CHECK ((slot = 'pending') = (expires_at IS NOT NULL))
);

CREATE TABLE integration.used_nonces (
    instance_id uuid NOT NULL REFERENCES integration.instances,
    nonce       text NOT NULL,
    expires_at  timestamptz NOT NULL,
    PRIMARY KEY (instance_id, nonce)
);
CREATE INDEX used_nonces_expires_at ON integration.used_nonces (expires_at);

-- Sekrety czytane przez API.
CREATE TABLE integration.api_secrets (
    name        text PRIMARY KEY CHECK (name IN ('google_oidc_client_secret')),
    ciphertext  bytea NOT NULL,
    key_version text NOT NULL,
    hint        text CHECK (length(hint) <= 4),
    updated_at  timestamptz NOT NULL DEFAULT now()
);

-- Sekrety czytane wyłącznie przez worker. API je zapisuje, ale nie widzi kolumny ciphertext.
CREATE TABLE integration.worker_secrets (
    name        text PRIMARY KEY CHECK (name IN ('tmdb_api_key', 'tvdb_api_key', 'smtp_password')),
    ciphertext  bytea NOT NULL,
    key_version text NOT NULL,
    hint        text CHECK (length(hint) <= 4),
    updated_at  timestamptz NOT NULL DEFAULT now()
);

GRANT SELECT, INSERT, UPDATE ON integration.instances TO filmodex_secrets_api;
GRANT SELECT, INSERT, UPDATE, DELETE ON
    integration.registration_codes,
    integration.instance_secrets,
    integration.used_nonces,
    integration.api_secrets
    TO filmodex_secrets_api;

GRANT INSERT, UPDATE, DELETE ON integration.worker_secrets TO filmodex_secrets_api;
GRANT SELECT (name, key_version, hint, updated_at) ON integration.worker_secrets TO filmodex_secrets_api;

GRANT SELECT ON integration.worker_secrets TO filmodex_secrets_worker;
