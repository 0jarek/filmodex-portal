-- Test klucza na życzenie administratora. Sprawdza go worker, bo API nie umie odczytać zapisanego klucza.
CREATE TABLE integration.key_tests (
    test_id     uuid PRIMARY KEY,
    -- Właśnie wpisany klucz, zaszyfrowany dla workera. NULL oznacza klucz zapisany. Po sprawdzeniu znika.
    ciphertext  bytea,
    is_saved    boolean NOT NULL,
    result      text,
    created_at  timestamptz NOT NULL DEFAULT now(),
    finished_at timestamptz,
    CHECK (is_saved OR (ciphertext IS NULL) = (finished_at IS NOT NULL))
);
GRANT INSERT, DELETE ON integration.key_tests TO filmodex_secrets_api;
GRANT SELECT (test_id, result, created_at, finished_at) ON integration.key_tests TO filmodex_secrets_api;
GRANT SELECT, DELETE ON integration.key_tests TO filmodex_secrets_worker;
GRANT UPDATE (ciphertext, result, finished_at) ON integration.key_tests TO filmodex_secrets_worker;
