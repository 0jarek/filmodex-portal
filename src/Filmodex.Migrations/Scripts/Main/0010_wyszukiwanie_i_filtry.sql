-- Oba rozszerzenia są "trusted", więc może je dodać właściciel bazy.
CREATE EXTENSION unaccent SCHEMA catalog;
CREATE EXTENSION fuzzystrmatch SCHEMA catalog;

-- Tekst do porównywania: małe litery, bez znaków diakrytycznych, apostrofów i interpunkcji. "Śnięty!" -> "sniety".
-- Jawna kolacja sprawia, że wynik nie zależy od ustawień serwera i może być w kolumnie wyliczanej.
CREATE FUNCTION catalog.search_text(value text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
RETURN trim(regexp_replace(
    lower(catalog.unaccent('catalog.unaccent'::regdictionary, regexp_replace(normalize(value, NFKC), '[''’‘`]', '', 'g')) COLLATE pg_c_utf8),
    '[^[:alnum:]]+' COLLATE pg_c_utf8, ' ', 'g'));

-- Drobna literówka: jedna zmiana, dwie w długim słowie albo zamienione sąsiednie litery.
-- Krótkich słów i samych cyfr nie zgadujemy. Granice długości wynikają też z limitu funkcji levenshtein (255 bajtów).
CREATE FUNCTION catalog.is_typo(word text, typed text) RETURNS boolean
LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
RETURN CASE
    WHEN length(typed) NOT BETWEEN 4 AND 60 OR abs(length(word) - length(typed)) > 2 OR typed ~ '^[0-9]+$' THEN false
    WHEN catalog.levenshtein_less_equal(word, typed, 2) > 2 THEN false
    WHEN length(typed) >= 8 OR catalog.levenshtein_less_equal(word, typed, 2) < 2 THEN true
    ELSE length(word) = length(typed) AND EXISTS (
        SELECT FROM generate_series(1, length(word) - 1) i
        WHERE left(word, i - 1) || substr(word, i + 1, 1) || substr(word, i, 1) || substr(word, i + 2) = typed)
END;

-- Ten sam gatunek z polskiej i angielskiej biblioteki dostaje jeden klucz. Nieznany zostaje sobą.
-- Kolejność kluczy jest taka jak nazw w kolumnie genres. Po zmianie słownika trzeba przeliczyć kolumnę genre_keys.
CREATE FUNCTION catalog.genre_keys(genres jsonb) RETURNS text[]
LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN (
    SELECT array_agg(coalesce(d.genre, nullif(catalog.search_text(g.name), ''), g.name) ORDER BY g.position)
    FROM jsonb_array_elements_text(CASE WHEN jsonb_typeof(genres) = 'array' THEN genres ELSE '[]' END) WITH ORDINALITY g(name, position)
    LEFT JOIN (VALUES
        ('akcja', 'action'), ('action', 'action'),
        ('przygodowy', 'adventure'), ('przygoda', 'adventure'), ('adventure', 'adventure'),
        ('animacja', 'animation'), ('animowany', 'animation'), ('animation', 'animation'),
        ('biograficzny', 'biography'), ('biografia', 'biography'), ('biography', 'biography'),
        ('komedia', 'comedy'), ('comedy', 'comedy'),
        ('kryminal', 'crime'), ('kryminalny', 'crime'), ('crime', 'crime'),
        ('dokumentalny', 'documentary'), ('dokument', 'documentary'), ('documentary', 'documentary'),
        ('dramat', 'drama'), ('drama', 'drama'),
        ('familijny', 'family'), ('rodzinny', 'family'), ('family', 'family'),
        ('fantasy', 'fantasy'),
        ('film noir', 'film_noir'), ('noir', 'film_noir'),
        ('historyczny', 'history'), ('history', 'history'), ('historical', 'history'),
        ('horror', 'horror'),
        ('muzyczny', 'music'), ('muzyka', 'music'), ('music', 'music'),
        ('musical', 'musical'),
        ('tajemnica', 'mystery'), ('mystery', 'mystery'),
        ('romans', 'romance'), ('romance', 'romance'),
        ('sci fi', 'science_fiction'), ('scifi', 'science_fiction'), ('science fiction', 'science_fiction'), ('fantastyka naukowa', 'science_fiction'),
        ('krotkometrazowy', 'short'), ('short', 'short'),
        ('sportowy', 'sport'), ('sport', 'sport'), ('sports', 'sport'),
        ('thriller', 'thriller'),
        ('film tv', 'tv_movie'), ('tv movie', 'tv_movie'), ('film telewizyjny', 'tv_movie'),
        ('wojenny', 'war'), ('war', 'war'),
        ('western', 'western')
    ) d(alias, genre) ON d.alias = catalog.search_text(g.name));

GRANT EXECUTE ON FUNCTION catalog.search_text(text) TO filmodex_catalog, filmodex_search;
GRANT EXECUTE ON FUNCTION catalog.genre_keys(jsonb) TO filmodex_catalog;
GRANT EXECUTE ON FUNCTION catalog.is_typo(text, text) TO filmodex_search;

-- Kolumny wyliczane same nadążają za importem i ręczną edycją.
ALTER TABLE catalog.media_titles ADD COLUMN search_title text GENERATED ALWAYS AS (catalog.search_text(title)) STORED;
ALTER TABLE catalog.media ADD COLUMN search_title text GENERATED ALWAYS AS (catalog.search_text(original_title)) STORED;
ALTER TABLE catalog.media_details ADD COLUMN genre_keys text[] GENERATED ALWAYS AS (catalog.genre_keys(genres)) STORED;
