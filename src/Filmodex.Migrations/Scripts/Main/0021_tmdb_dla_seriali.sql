-- Jedyne miejsce, które mówi, o co pytać TMDB. Ten sam numer może oznaczać film i serial, więc seriale mają przedrostek "tv:".
-- Filmy zachowują dotychczasowy zapis, dlatego ich wyniki są nadal ważne. Po ID TVDB TMDB umie znaleźć tylko serial.
CREATE VIEW catalog.tmdb_lookups AS
SELECT m.media_id, CASE m.type
    WHEN 'movie' THEN coalesce('tmdb:' || tmdb.value, 'imdb:' || imdb.value)
    -- Podzapytanie, bo baza wykonuje je tylko dla seriali bez dwóch pierwszych ID. Złączenie spowalniało każdą listę.
    WHEN 'series' THEN coalesce('tv:tmdb:' || tmdb.value, 'tv:imdb:' || imdb.value,
        (SELECT 'tv:tvdb:' || value FROM catalog.external_ids tvdb WHERE tvdb.media_id = m.media_id AND tvdb.provider = 'tvdb')) END AS lookup
FROM catalog.media m
LEFT JOIN catalog.external_ids tmdb ON tmdb.media_id = m.media_id AND tmdb.provider = 'tmdb'
LEFT JOIN catalog.external_ids imdb ON imdb.media_id = m.media_id AND imdb.provider = 'imdb';

ALTER TABLE catalog.vod_checks
    -- Tylko seriale, bez odcinków specjalnych.
    ADD COLUMN season_count  integer,
    ADD COLUMN episode_count integer;

CREATE OR REPLACE VIEW catalog.vod AS
SELECT i.media_id, s.enabled, s.country, i.lookup, c.next_check_at,
    c.checked_at, c.link,
    CASE
        WHEN NOT s.enabled THEN 'disabled'
        WHEN i.lookup IS NULL THEN 'unmatched'
        WHEN c.checked_at IS NULL THEN 'unchecked'
        WHEN NOT c.found THEN 'unmatched'
        WHEN EXISTS (SELECT FROM catalog.vod_offers o WHERE o.media_id = i.media_id) THEN 'available'
        ELSE 'none'
    END AS status,
    c.season_count, c.episode_count
FROM catalog.tmdb_lookups i
-- LIMIT mówi planiście, że wiersz jest jeden. Bez tego zgaduje 800 i kilka razy zwalnia katalog.
CROSS JOIN (SELECT enabled, country FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.vod_checks c ON c.media_id = i.media_id AND c.lookup = i.lookup AND c.country = s.country
    AND (c.checked_at IS NULL OR c.checked_at > now() - interval '180 days');

CREATE OR REPLACE VIEW catalog.ratings AS
SELECT m.media_id, coalesce(c.vote_average, m.community_rating) AS value,
    CASE WHEN c.vote_average IS NOT NULL THEN 'tmdb' WHEN m.community_rating IS NOT NULL THEN 'jellyfin' END AS source,
    CASE WHEN c.vote_average IS NOT NULL THEN c.vote_count END AS votes
FROM catalog.media m
JOIN catalog.tmdb_lookups i ON i.media_id = m.media_id
CROSS JOIN (SELECT enabled FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.vod_checks c ON s.enabled AND c.media_id = m.media_id AND c.lookup = i.lookup
    AND c.checked_at > now() - interval '180 days';

-- Jellyfin nie podaje krajów seriali. Kolejność: ręczna poprawka (także pusta), Jellyfin, TMDB.
ALTER TABLE catalog.media ADD COLUMN tmdb_country_codes text[];
ALTER TABLE catalog.media ALTER COLUMN country_codes SET EXPRESSION AS (
    coalesce(catalog.country_codes(countries), CASE WHEN 'countries' = ANY (manual_fields) THEN NULL ELSE tmdb_country_codes END));
