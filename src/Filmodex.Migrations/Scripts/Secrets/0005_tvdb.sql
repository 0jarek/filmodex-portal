-- PIN jest potrzebny tylko do kluczy TVDB opłacanych przez użytkownika.
ALTER TABLE integration.worker_secrets DROP CONSTRAINT worker_secrets_name_check;
ALTER TABLE integration.worker_secrets ADD CONSTRAINT worker_secrets_name_check CHECK (name IN ('tmdb_api_key', 'tvdb_api_key', 'tvdb_pin', 'smtp_password'));

ALTER TABLE integration.key_tests ADD COLUMN service text NOT NULL DEFAULT 'tmdb' CHECK (service IN ('tmdb', 'tvdb'));
GRANT SELECT (service) ON integration.key_tests TO filmodex_secrets_api;
