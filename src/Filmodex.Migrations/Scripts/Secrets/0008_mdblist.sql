-- Klucz MDBList: dodatkowe oceny.
ALTER TABLE integration.worker_secrets DROP CONSTRAINT worker_secrets_name_check;
ALTER TABLE integration.worker_secrets ADD CONSTRAINT worker_secrets_name_check CHECK (name IN ('tmdb_api_key', 'tvdb_api_key', 'tvdb_pin', 'mdblist_api_key', 'smtp_password'));
ALTER TABLE integration.key_tests DROP CONSTRAINT key_tests_service_check;
ALTER TABLE integration.key_tests ADD CONSTRAINT key_tests_service_check CHECK (service IN ('tmdb', 'tvdb', 'mdblist'));
