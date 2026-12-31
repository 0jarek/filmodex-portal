-- Własny obrazek administratora przy źródle ocen, zamiast znaku narysowanego dla Filmodexu. Bez wiersza portal pokazuje swój znak.
-- Nazwy źródeł zna RatingSigns.cs, a rysunki strona (web/src/signs.ts).
CREATE TABLE catalog.rating_signs (
    source     text PRIMARY KEY CHECK (source ~ '^[a-z]{1,30}$' AND source !~ '\n'),
    -- Mały WebP zapisany od nowa przez portal.
    image      bytea NOT NULL CHECK (octet_length(image) <= 200000),
    changed_at timestamptz NOT NULL DEFAULT now()
);
