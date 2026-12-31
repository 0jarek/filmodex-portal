ALTER TABLE identity.users
    ADD COLUMN password_hash text,
    ADD COLUMN is_main_admin boolean NOT NULL DEFAULT false;

-- W bazie jest tylko skrót tokenu, więc jej odczyt nie pozwala przejąć sesji.
CREATE TABLE identity.sessions (
    token_hash   bytea PRIMARY KEY,
    user_id      uuid NOT NULL REFERENCES identity.users ON DELETE CASCADE,
    created_at   timestamptz NOT NULL DEFAULT now(),
    last_seen_at timestamptz NOT NULL DEFAULT now(),
    expires_at   timestamptz NOT NULL
);
CREATE INDEX sessions_user_id ON identity.sessions (user_id);
CREATE INDEX sessions_expires_at ON identity.sessions (expires_at);

-- Liczniki prób, wspólne dla wszystkich replik API.
CREATE TABLE identity.rate_limits (
    key        text PRIMARY KEY,
    hits       integer NOT NULL,
    expires_at timestamptz NOT NULL
);
CREATE INDEX rate_limits_expires_at ON identity.rate_limits (expires_at);

ALTER TABLE availability.instances
    ADD COLUMN jellyfin_version text,
    ADD COLUMN plugin_version text;
