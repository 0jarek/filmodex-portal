ALTER TABLE identity.users
    ADD COLUMN blocked_at timestamptz,
    ADD COLUMN is_test_account boolean NOT NULL DEFAULT false;
