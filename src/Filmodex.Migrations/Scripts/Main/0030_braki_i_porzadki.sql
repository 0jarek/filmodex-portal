-- BRAKI W SERIALACH I PORZĄDKI W BIBLIOTECE

-- Sezony z tej samej odpowiedzi TMDB, z której są liczby: [{"number": 1, "episodes": 10, "aired": 10}], bez odcinków specjalnych.
-- NULL: jeszcze nie przyszły. Pojawią się przy najbliższym zwykłym odświeżeniu, bez dodatkowych zapytań.
ALTER TABLE catalog.vod_checks ADD COLUMN season_list jsonb;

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
    c.season_count, c.episode_count, c.found, c.error, c.season_list
FROM catalog.tmdb_lookups i
CROSS JOIN (SELECT enabled, country FROM catalog.vod_settings LIMIT 1) s
LEFT JOIN catalog.vod_checks c ON c.media_id = i.media_id AND c.lookup = i.lookup AND c.country = s.country
    AND (c.checked_at IS NULL OR c.checked_at > now() - interval '180 days');

-- Czy plik ma ścieżkę bez podanego języka. Wtedy nie wiadomo, czy brakuje w nim polskiej.
CREATE FUNCTION availability.has_unnamed(tracks jsonb) RETURNS boolean
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN EXISTS (SELECT FROM jsonb_array_elements(tracks) track WHERE coalesce(track->>'language', '') IN ('', 'und'));
CREATE FUNCTION availability.most_channels(tracks jsonb) RETURNS integer
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN (SELECT max(CASE WHEN jsonb_typeof(track->'channels') = 'number' THEN (track->>'channels')::numeric::integer END) FROM jsonb_array_elements(tracks) track);
GRANT EXECUTE ON FUNCTION availability.has_unnamed(jsonb), availability.most_channels(jsonb) TO filmodex_availability, filmodex_search;

ALTER TABLE availability.copies
    ADD COLUMN audio_unnamed boolean GENERATED ALWAYS AS (availability.has_unnamed(audio)) STORED,
    ADD COLUMN subtitles_unnamed boolean GENERATED ALWAYS AS (availability.has_unnamed(subtitles)) STORED,
    -- Najwięcej kanałów w jednej ścieżce.
    ADD COLUMN channels integer GENERATED ALWAYS AS (availability.most_channels(audio)) STORED;
GRANT SELECT (audio_unnamed, subtitles_unnamed, channels) ON availability.copies TO filmodex_search;

-- Co administrator pominął na liście. Dotyczy serwera, więc widzą to wszyscy, którzy nim zarządzają.
CREATE TABLE availability.tidy_skips (
    instance_id uuid NOT NULL REFERENCES availability.instances ON DELETE CASCADE,
    media_id    uuid NOT NULL,
    area        text NOT NULL CHECK (area IN ('gaps', 'duplicates', 'quality', 'polish')),
    -- -1: cały tytuł.
    season      integer NOT NULL DEFAULT -1 CHECK (season >= -1),
    created_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (instance_id, media_id, area, season)
);

-- Bez wiersza obowiązuje 720.
CREATE TABLE availability.tidy_settings (
    instance_id uuid PRIMARY KEY REFERENCES availability.instances ON DELETE CASCADE,
    low_below   integer NOT NULL CHECK (low_below IN (720, 1080, 1440, 2160))
);
GRANT SELECT ON availability.tidy_skips, availability.tidy_settings TO filmodex_search;
