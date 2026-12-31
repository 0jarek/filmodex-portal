-- Ten sam język bywa zapisany dwoma kodami ISO 639-2.
CREATE FUNCTION availability.language_code(code text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN coalesce('{"alb":"sqi","arm":"hye","baq":"eus","bur":"mya","chi":"zho","cze":"ces","dut":"nld","fre":"fra","geo":"kat","ger":"deu","gre":"ell","ice":"isl","mac":"mkd","mao":"mri","may":"msa","per":"fas","rum":"ron","slo":"slk","tib":"bod","wel":"cym"}'::jsonb ->> code, code);

-- Języki ścieżek bez powtórzeń i bez nieznanych.
CREATE FUNCTION availability.languages(tracks jsonb) RETURNS text[]
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN (
    SELECT coalesce(array_agg(DISTINCT availability.language_code(track->>'language')), '{}') FROM jsonb_array_elements(tracks) track
    WHERE track->>'language' NOT IN ('', 'und'));

GRANT EXECUTE ON FUNCTION availability.language_code(text), availability.languages(jsonb) TO filmodex_availability, filmodex_search;

-- Filtry czytają gotowe wartości. Rozbieranie JSON-a z dziesiątek tysięcy odcinków przy każdym zapytaniu trwało za długo.
ALTER TABLE availability.copies
    -- Te same progi co etykieta jakości w web/src/format.ts.
    ADD COLUMN quality text GENERATED ALWAYS AS (CASE
        WHEN greatest(coalesce(height, 0), coalesce(width, 0) * 9 / 16.0) >= 2000 THEN '4K'
        WHEN greatest(coalesce(height, 0), coalesce(width, 0) * 9 / 16.0) >= 1400 THEN '1440p'
        WHEN greatest(coalesce(height, 0), coalesce(width, 0) * 9 / 16.0) >= 1000 THEN '1080p'
        WHEN greatest(coalesce(height, 0), coalesce(width, 0) * 9 / 16.0) >= 700 THEN '720p'
        WHEN greatest(coalesce(height, 0), coalesce(width, 0) * 9 / 16.0) >= 1 THEN 'SD' END) STORED,
    ADD COLUMN audio_languages text[] GENERATED ALWAYS AS (availability.languages(audio)) STORED,
    ADD COLUMN subtitle_languages text[] GENERATED ALWAYS AS (availability.languages(subtitles)) STORED;

-- source_language to sam kod języka. Dzięki niemu tytuł odcinka może być w języku strony.
GRANT SELECT (quality, audio_languages, subtitle_languages, source_language) ON availability.copies TO filmodex_search;
