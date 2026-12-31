-- Skróty kluczy szyfrujących. Trafiają do kopii, żeby przy odtwarzaniu było wiadomo, czy klucze pasują.
-- Klucza nie da się z nich odtworzyć. Proces kopii samych kluczy nie widzi.
CREATE TABLE integration.key_marks (
    owner    text NOT NULL CHECK (owner IN ('api', 'worker')),
    position integer NOT NULL,
    mark     text NOT NULL CHECK (mark ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (owner, position)
);
GRANT SELECT, INSERT, UPDATE, DELETE ON integration.key_marks TO filmodex_secrets_api, filmodex_secrets_worker;
