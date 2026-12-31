-- Zmienia się przy każdej zmianie hasła, MFA i blokadzie. Logowanie zaczęte wcześniej nie dostanie już sesji.
ALTER TABLE identity.users ADD COLUMN security_stamp uuid NOT NULL DEFAULT gen_random_uuid();

-- Kiedy ostatnio potwierdzono tożsamość w tej sesji. Stare sesje mają NULL, czyli muszą potwierdzić.
ALTER TABLE identity.sessions ADD COLUMN confirmed_at timestamptz;
ALTER TABLE identity.sessions ALTER COLUMN confirmed_at SET DEFAULT now();

CREATE TABLE identity.totp (
    user_id      uuid PRIMARY KEY REFERENCES identity.users ON DELETE CASCADE,
    -- Zaszyfrowane kluczem z pliku api_encryption_keys, którego w bazie nie ma.
    ciphertext   bytea NOT NULL,
    key_version  text NOT NULL,
    confirmed_at timestamptz,
    -- Numer ostatnio użytego okna. Ten sam kod nie zadziała drugi raz.
    last_step    bigint NOT NULL DEFAULT 0
);

CREATE TABLE identity.recovery_codes (
    user_id   uuid NOT NULL REFERENCES identity.users ON DELETE CASCADE,
    code_hash bytea NOT NULL,
    used_at   timestamptz,
    PRIMARY KEY (user_id, code_hash)
);

CREATE TABLE identity.passkeys (
    credential_id bytea PRIMARY KEY,
    passkey_id    uuid NOT NULL UNIQUE,
    user_id       uuid NOT NULL REFERENCES identity.users ON DELETE CASCADE,
    public_key    bytea NOT NULL,
    sign_count    bigint NOT NULL,
    name          text NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now(),
    last_used_at  timestamptz
);
CREATE INDEX passkeys_user_id ON identity.passkeys (user_id);

-- Konto u dostawcy rozpoznajemy po stałym identyfikatorze (subject), nigdy po adresie e-mail.
CREATE TABLE identity.external_logins (
    provider   text NOT NULL,
    subject    text NOT NULL,
    user_id    uuid NOT NULL REFERENCES identity.users ON DELETE CASCADE,
    email      text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (provider, subject),
    UNIQUE (provider, user_id)
);

-- Krótkie stany w trakcie logowania, wspólne dla replik API. To nie są sesje i nie dają dostępu do danych.
CREATE TABLE identity.flows (
    token_hash     bytea PRIMARY KEY,
    kind           text NOT NULL,
    user_id        uuid REFERENCES identity.users ON DELETE CASCADE,
    security_stamp uuid,
    data           text NOT NULL,
    expires_at     timestamptz NOT NULL
);
CREATE INDEX flows_user_id ON identity.flows (user_id);
CREATE INDEX flows_expires_at ON identity.flows (expires_at);

ALTER TABLE identity.settings ADD COLUMN google_client_id text;

CREATE FUNCTION identity.has_mfa(uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT EXISTS (SELECT FROM identity.totp WHERE user_id = $1 AND confirmed_at IS NOT NULL)
        OR EXISTS (SELECT FROM identity.passkeys WHERE user_id = $1)
$$;
GRANT EXECUTE ON FUNCTION identity.has_mfa(uuid) TO filmodex_identity;
