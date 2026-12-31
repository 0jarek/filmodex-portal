-- Szukanie w opisie, postaciach, kolekcji i tytułach odcinków. Tekst upraszcza się przy zapisie, a nie przy każdym pytaniu.
-- Spacja na początku pozwala szukać od początku słowa.
CREATE FUNCTION catalog.characters_text(people jsonb) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN (
    SELECT string_agg(' ' || name, E'\n' ORDER BY name) FROM (
        SELECT DISTINCT catalog.search_text(p->>'character') AS name
        FROM jsonb_array_elements(CASE WHEN jsonb_typeof(people) = 'array' THEN people ELSE '[]' END) p
    ) names WHERE name <> '');
GRANT EXECUTE ON FUNCTION catalog.characters_text(jsonb) TO filmodex_catalog;

ALTER TABLE catalog.media_details
    ADD COLUMN search_characters text GENERATED ALWAYS AS (catalog.characters_text(people)) STORED,
    ADD COLUMN search_overview text GENERATED ALWAYS AS (' ' || catalog.search_text(overview)) STORED;
ALTER TABLE catalog.vod_checks ADD COLUMN search_collection text GENERATED ALWAYS AS (' ' || catalog.search_text(collection_name)) STORED;
ALTER TABLE catalog.episodes ADD COLUMN search_titles text GENERATED ALWAYS AS (
    ' ' || coalesce(catalog.search_text(title_pl), '') || E'\n ' || coalesce(catalog.search_text(title_en), '')) STORED;

-- Kolekcja pochodzi z TMDB, więc znika razem z resztą danych stamtąd.
CREATE VIEW catalog.collections AS
SELECT c.media_id, c.collection_name AS name, c.search_collection FROM catalog.vod_checks c
WHERE c.collection_name IS NOT NULL AND (SELECT enabled FROM catalog.vod_settings LIMIT 1);
GRANT SELECT ON catalog.collections TO filmodex_search;

CREATE OR REPLACE VIEW catalog.known_episodes AS
SELECT e.media_id, e.season_number, e.episode_number, e.air_date, e.title_pl, e.title_en, e.search_titles
FROM catalog.episodes e JOIN catalog.tvdb t ON t.media_id = e.media_id
WHERE e.source = 'tvdb' AND t.enabled AND t.found AND t.checked_at IS NOT NULL;

-- Rola dostępności nie widzi schematu catalog, dlatego funkcja działa z prawami właściciela. „Odcinek 5” to nie tytuł.
CREATE FUNCTION availability.episode_text(title text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE SECURITY DEFINER
RETURN (SELECT CASE WHEN x ~ '^(odcinek|episode) ?[0-9]+$' THEN NULL ELSE ' ' || nullif(x, '') END FROM (SELECT catalog.search_text(title) AS x) t);
REVOKE ALL ON FUNCTION availability.episode_text(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION availability.episode_text(text) TO filmodex_availability;
ALTER TABLE availability.copies ADD COLUMN search_episode text GENERATED ALWAYS AS (availability.episode_text(episode_title)) STORED;
GRANT SELECT (search_episode) ON availability.copies TO filmodex_search;

-- Indeksy na fragmenty słów. Bez nich każde szukanie czytałoby wszystkie opisy.
CREATE EXTENSION pg_trgm SCHEMA catalog;
CREATE INDEX media_search_title ON catalog.media USING gin (search_title catalog.gin_trgm_ops);
CREATE INDEX media_titles_search_title ON catalog.media_titles USING gin (search_title catalog.gin_trgm_ops);
CREATE INDEX media_details_search ON catalog.media_details USING gin (
    search_people catalog.gin_trgm_ops, replace(search_people, ' ', '') catalog.gin_trgm_ops,
    search_characters catalog.gin_trgm_ops, search_overview catalog.gin_trgm_ops);
CREATE INDEX episodes_search ON catalog.episodes USING gin (search_titles catalog.gin_trgm_ops);
CREATE INDEX copies_search_episode ON availability.copies USING gin (search_episode catalog.gin_trgm_ops) WHERE search_episode IS NOT NULL;

-- Prywatne: czyta je i zmienia tylko ich właściciel. Bez nazwy to ostatnio szukane.
CREATE TABLE user_data.searches (
    search_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id   uuid NOT NULL,
    name      text,
    -- Adres wyników, np. "?genre=horror".
    query     text NOT NULL,
    -- To, co ktoś wpisał.
    phrase    text NOT NULL,
    used_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX searches_user ON user_data.searches (user_id, used_at DESC);
CREATE UNIQUE INDEX searches_recent ON user_data.searches (user_id, phrase) WHERE name IS NULL;
CREATE UNIQUE INDEX searches_name ON user_data.searches (user_id, name) WHERE name IS NOT NULL;
