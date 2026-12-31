ALTER TABLE identity.users
    -- Moderator i administrator instancji widzą tylko tę nazwę, nigdy adres.
    ADD COLUMN display_name text NOT NULL DEFAULT 'Użytkownik',
    ADD COLUMN is_moderator boolean NOT NULL DEFAULT false,
    ADD COLUMN email_verified_at timestamptz;
UPDATE identity.users SET display_name = CASE
    WHEN is_test_account THEN 'Testowy administrator' WHEN is_main_admin THEN 'Administrator' ELSE display_name END;

-- Kto zarządza którym serwerem. To co innego niż prawo do oglądania dostępności (availability.user_assignments).
CREATE TABLE identity.instance_admins (
    user_id     uuid NOT NULL REFERENCES identity.users ON DELETE CASCADE,
    instance_id uuid NOT NULL,
    PRIMARY KEY (user_id, instance_id)
);

ALTER TABLE identity.sessions
    ADD COLUMN session_id uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    ADD COLUMN user_agent text;

-- Jednorazowe linki. Token zna tylko odbiorca, w bazie jest jego skrót.
CREATE TABLE identity.links (
    link_id    uuid PRIMARY KEY,
    token_hash bytea NOT NULL UNIQUE,
    kind       text NOT NULL CHECK (kind IN ('invitation', 'reset', 'verification')),
    email      text NOT NULL,
    user_id    uuid REFERENCES identity.users ON DELETE CASCADE,
    -- Link wysłany pocztą potwierdza adres. Skopiowany z ekranu nie.
    mailed     boolean NOT NULL,
    -- Puste, gdy ktoś sam poprosił o link.
    created_by uuid,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    used_at    timestamptz,
    CHECK ((kind = 'invitation') = (user_id IS NULL))
);
CREATE INDEX links_user_id ON identity.links (user_id);
CREATE INDEX links_expires_at ON identity.links (expires_at);

CREATE TABLE identity.settings (
    only_row            boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    public_registration boolean NOT NULL DEFAULT false
);
INSERT INTO identity.settings DEFAULT VALUES;

-- Audyt: bez haseł, tokenów i linków. Wpisów nie da się zmienić, usuwa je tylko sprzątanie po roku.
CREATE TABLE identity.audit (
    position    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    created_at  timestamptz NOT NULL DEFAULT now(),
    actor_id    uuid,
    action      text NOT NULL,
    subject_id  uuid,
    instance_id uuid,
    details     jsonb
);
CREATE INDEX audit_created_at ON identity.audit (created_at);
REVOKE UPDATE ON identity.audit FROM filmodex_identity;
