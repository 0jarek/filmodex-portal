-- Cztery obszary danych. Każdy ma własną rolę, która widzi tylko swój schemat.
CREATE SCHEMA identity;
CREATE SCHEMA catalog;
CREATE SCHEMA availability;
CREATE SCHEMA user_data;

GRANT USAGE ON SCHEMA identity TO filmodex_identity;
GRANT USAGE ON SCHEMA catalog TO filmodex_catalog, filmodex_search;
GRANT USAGE ON SCHEMA availability TO filmodex_availability, filmodex_search;
GRANT USAGE ON SCHEMA user_data TO filmodex_user_data;

-- Nowe tabele dostają uprawnienia swojej roli automatycznie.
ALTER DEFAULT PRIVILEGES IN SCHEMA identity GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO filmodex_identity;
ALTER DEFAULT PRIVILEGES IN SCHEMA catalog GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO filmodex_catalog;
ALTER DEFAULT PRIVILEGES IN SCHEMA availability GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO filmodex_availability;
ALTER DEFAULT PRIVILEGES IN SCHEMA user_data GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO filmodex_user_data;

ALTER DEFAULT PRIVILEGES IN SCHEMA identity GRANT USAGE ON SEQUENCES TO filmodex_identity;
ALTER DEFAULT PRIVILEGES IN SCHEMA catalog GRANT USAGE ON SEQUENCES TO filmodex_catalog;
ALTER DEFAULT PRIVILEGES IN SCHEMA availability GRANT USAGE ON SEQUENCES TO filmodex_availability;
ALTER DEFAULT PRIVILEGES IN SCHEMA user_data GRANT USAGE ON SEQUENCES TO filmodex_user_data;

ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;

-- Rola wyszukiwarki NIE dostaje nowych tabel automatycznie. Każdą trzeba jej nadać świadomie,
-- żeby kolejka moderacji i zadania importu nie wyciekły przez wyszukiwanie.
