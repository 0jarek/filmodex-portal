-- Rdzeń każdego obszaru. Kolejne kolumny i tabele dokładają następne migracje.
-- Między schematami nie ma kluczy obcych: łączą je tylko UUID.

CREATE TABLE identity.users (
    user_id          uuid PRIMARY KEY,
    email            text NOT NULL,
    email_normalized text NOT NULL UNIQUE,
    created_at       timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE catalog.media (
    media_id   uuid PRIMARY KEY,
    -- Model od początku przewiduje seriale.
    type       text NOT NULL CHECK (type IN ('movie', 'series', 'season', 'episode')),
    year       integer,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE availability.instances (
    instance_id uuid PRIMARY KEY,
    name        text NOT NULL,
    -- Tryb dostępu bez CHECK: nieznana wartość ma oznaczać brak dostępu, a nie błąd.
    access_mode text NOT NULL DEFAULT 'assigned',
    created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE user_data.watchlist (
    user_id  uuid NOT NULL,
    media_id uuid NOT NULL,
    added_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, media_id)
);

GRANT SELECT ON catalog.media, availability.instances TO filmodex_search;
